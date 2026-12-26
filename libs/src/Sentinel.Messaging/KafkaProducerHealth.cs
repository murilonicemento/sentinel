using System.Collections.Concurrent;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Sentinel.Messaging;

/// <summary>
/// The producers of this process whose latest result was a fatal error (<see cref="RecoverableProducer{TKey,TValue}"/>).
/// A producer leaves the list on its next successful delivery, after it was rebuilt; while any producer is in it, the
/// <c>kafka-producers</c> health check is unhealthy, so readiness shows a service that cannot publish.
/// </summary>
public static class KafkaProducerHealth
{
    public const string CheckName = "kafka-producers";

    private static readonly ConcurrentDictionary<object, string> Fatal = new(ReferenceEqualityComparer.Instance);

    /// <summary>The producers in a fatal state, as "client name: error code"; never the error text, which may hold hosts.</summary>
    public static IReadOnlyCollection<string> FatalProducers => Fatal.Values.ToArray();

    internal static void Failed(object producer, string name, Error error) => Fatal[producer] = $"{name}: {error.Code}";

    internal static void Succeeded(object producer) => Fatal.TryRemove(producer, out _);

    internal static void Forget(object producer) => Fatal.TryRemove(producer, out _);

    /// <summary>Healthy unless a producer of this process is in a fatal state.</summary>
    public static HealthCheckResult Check()
    {
        var fatal = FatalProducers;
        return fatal.Count == 0
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy(
                $"Kafka producer(s) failed with a fatal error and were not delivered since: {string.Join(", ", fatal)}");
    }

    /// <summary>Registers the <c>kafka-producers</c> check with the given tags (the readiness tag, in the APIs).</summary>
    public static IHealthChecksBuilder AddKafkaProducers(this IHealthChecksBuilder builder, params string[] tags) =>
        builder.AddCheck(CheckName, Check, tags);

    /// <summary>Forgets every producer. For tests only.</summary>
    public static void Reset() => Fatal.Clear();
}
