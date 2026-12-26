namespace Sentinel.DeadLetterReplay;

/// <summary>Command-line options. Without <c>--execute</c> the tool only lists what it would replay.</summary>
internal sealed record ReplayOptions
{
    public required string BootstrapServers { get; init; }
    public required string DeadLetterTopic { get; init; }

    /// <summary>
    /// Consumer group that must reprocess the replay. Filters dead letters that record their group, and is required
    /// for those that do not (<c>geospatial-dead-letter</c>).
    /// </summary>
    public string? Group { get; init; }

    public IReadOnlySet<string> ErrorCodes { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public string? OriginalTopic { get; init; }

    /// <summary>Publishes to this topic instead of the original one (for example <c>audit-events-replay</c>).</summary>
    public string? TargetTopic { get; init; }

    public DateTimeOffset? FailedFrom { get; init; }
    public DateTimeOffset? FailedUntil { get; init; }
    public int? Partition { get; init; }
    public long? FromOffset { get; init; }
    public long? UntilOffset { get; init; }
    public int? Max { get; init; }
    public bool Execute { get; init; }

    public const string Usage = """
        Republishes dead letters to their original topic, addressed to the consumer group that failed.

        Usage: dotnet run --project tools/src/Sentinel.DeadLetterReplay -- --bootstrap-servers <hosts>
               --dead-letter-topic <topic> [filters] [--execute]

          --bootstrap-servers <hosts>   Kafka bootstrap servers (required)
          --dead-letter-topic <topic>   dead-letter topic to read (required)
          --group <group>               consumer group that reprocesses the replay; required for
                                        geospatial-dead-letter, a filter for the others
          --error-code <code>           only dead letters with this code (repeatable)
          --original-topic <topic>      only dead letters from this topic
          --target-topic <topic>        publish here instead of the original topic
          --failed-from <instant>       only dead letters that failed at or after this ISO 8601 instant
          --failed-until <instant>      only dead letters that failed before this ISO 8601 instant
          --partition <n>               only this partition of the dead-letter topic
          --from-offset <n>             only dead-letter offsets at or after n (with --partition)
          --until-offset <n>            only dead-letter offsets before n (with --partition)
          --max <n>                     replay at most n dead letters
          --execute                     publish; without it, only lists what would be replayed

        Kafka credentials (SASL/SCRAM) come from the environment: KafkaSecurity__Username and
        KafkaSecurity__Password (KafkaSecurity__Mechanism defaults to ScramSha512). Without them it connects
        without authentication. KafkaSecurity__CaLocation (the PEM file of the broker's CA) turns on TLS; the
        compose broker requires it.
        """;

    /// <summary>Parses the arguments; returns null and an error message when they are invalid.</summary>
    public static (ReplayOptions? Options, string? Error) Parse(IReadOnlyList<string> args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var errorCodes = new HashSet<string>(StringComparer.Ordinal);
        var execute = false;
        for (var i = 0; i < args.Count; i++)
        {
            var name = args[i];
            if (name == "--execute")
            {
                execute = true;
                continue;
            }

            if (!KnownValues.Contains(name)) return (null, $"Unknown option '{name}'.");
            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return (null, $"Option '{name}' needs a value.");
            var value = args[++i];
            if (name == "--error-code") errorCodes.Add(value);
            else values[name] = value;
        }

        if (!values.TryGetValue("--bootstrap-servers", out var bootstrapServers))
            return (null, "--bootstrap-servers is required.");
        if (!values.TryGetValue("--dead-letter-topic", out var deadLetterTopic))
            return (null, "--dead-letter-topic is required.");

        try
        {
            var options = new ReplayOptions
            {
                BootstrapServers = bootstrapServers,
                DeadLetterTopic = deadLetterTopic,
                Group = values.GetValueOrDefault("--group"),
                ErrorCodes = errorCodes,
                OriginalTopic = values.GetValueOrDefault("--original-topic"),
                TargetTopic = values.GetValueOrDefault("--target-topic"),
                FailedFrom = Instant(values, "--failed-from"),
                FailedUntil = Instant(values, "--failed-until"),
                Partition = Integer(values, "--partition") is { } partition ? (int)partition : null,
                FromOffset = Integer(values, "--from-offset"),
                UntilOffset = Integer(values, "--until-offset"),
                Max = Integer(values, "--max") is { } max ? (int)max : null,
                Execute = execute
            };
            if ((options.FromOffset is not null || options.UntilOffset is not null) && options.Partition is null)
                return (null, "--from-offset and --until-offset need --partition.");
            if (options.Max is <= 0) return (null, "--max must be positive.");
            return (options, null);
        }
        catch (FormatException exception)
        {
            return (null, exception.Message);
        }
    }

    private static readonly HashSet<string> KnownValues =
    [
        "--bootstrap-servers", "--dead-letter-topic", "--group", "--error-code", "--original-topic", "--target-topic",
        "--failed-from", "--failed-until", "--partition", "--from-offset", "--until-offset", "--max"
    ];

    private static DateTimeOffset? Instant(Dictionary<string, string> values, string name) =>
        !values.TryGetValue(name, out var value) ? null
        : DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var instant) ? instant
        : throw new FormatException($"{name} must be an ISO 8601 instant.");

    private static long? Integer(Dictionary<string, string> values, string name) =>
        !values.TryGetValue(name, out var value) ? null
        : long.TryParse(value, out var number) && number >= 0 ? number
        : throw new FormatException($"{name} must be a non-negative integer.");
}
