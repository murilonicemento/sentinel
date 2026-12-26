using System.Text.RegularExpressions;
using Confluent.Kafka;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Moq;
using Xunit;

namespace Sentinel.Messaging.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class KafkaProducerHealthCollection
{
    // KafkaProducerHealth is process-wide.
    public const string Name = "kafka-producer-health";
}

[Collection(KafkaProducerHealthCollection.Name)]
public sealed class RecoverableProducerTests : IDisposable
{
    private static readonly Error Fatal = new(ErrorCode.ClusterAuthorizationFailed, "denied", isFatal: true);

    private readonly ManualTime _time = new();
    private readonly List<Mock<IProducer<string, string>>> _built = [];

    public RecoverableProducerTests() => KafkaProducerHealth.Reset();

    public void Dispose() => KafkaProducerHealth.Reset();

    private RecoverableProducer<string, string> Create(params Func<int, Mock<IProducer<string, string>>>[] behaviours) =>
        new(() =>
        {
            var producer = behaviours[Math.Min(_built.Count, behaviours.Length - 1)](_built.Count);
            producer.SetupGet(p => p.Name).Returns($"producer-{_built.Count}");
            _built.Add(producer);
            return producer.Object;
        }, _time);

    private static Mock<IProducer<string, string>> Failing(int _)
    {
        var producer = new Mock<IProducer<string, string>>();
        producer.Setup(p => p.ProduceAsync(It.IsAny<string>(), It.IsAny<Message<string, string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KafkaException(Fatal));
        return producer;
    }

    private static Mock<IProducer<string, string>> Working(int _)
    {
        var producer = new Mock<IProducer<string, string>>();
        producer.Setup(p => p.ProduceAsync(It.IsAny<string>(), It.IsAny<Message<string, string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DeliveryResult<string, string> { Status = PersistenceStatus.Persisted });
        return producer;
    }

    private static Task<DeliveryResult<string, string>> Send(IProducer<string, string> producer) =>
        producer.ProduceAsync("topic", new Message<string, string> { Key = "k", Value = "v" });

    [Fact]
    public async Task AfterAFatalSend_TheProducerIsRebuiltAndTheErrorRethrown()
    {
        using var producer = Create(Failing, Working);

        var error = await Assert.ThrowsAsync<KafkaException>(() => Send(producer));

        Assert.True(error.Error.IsFatal);
        Assert.Equal(2, _built.Count);
        _built[0].Verify(p => p.Dispose(), Times.Once);
        Assert.Equal(HealthStatus.Unhealthy, KafkaProducerHealth.Check().Status);

        await Send(producer);

        Assert.Equal(HealthStatus.Healthy, KafkaProducerHealth.Check().Status);
    }

    [Fact]
    public async Task WhileTheCausePersists_TheProducerIsRebuiltOncePerInterval()
    {
        using var producer = Create(Failing);

        await Assert.ThrowsAsync<KafkaException>(() => Send(producer));
        await Assert.ThrowsAsync<KafkaException>(() => Send(producer));
        Assert.Equal(2, _built.Count);

        _time.Advance(RecoverableProducer<string, string>.RebuildInterval);

        Assert.Equal(3, _built.Count);
        var status = KafkaProducerHealth.Check();
        Assert.Equal(HealthStatus.Unhealthy, status.Status);
        Assert.Contains("ClusterAuthorizationFailed", status.Description);
        Assert.DoesNotContain("denied", status.Description);
    }

    /// <summary>
    /// The case seen on the broker: librdkafka reports the fatal state to the error handler, maybe of a producer nobody
    /// sends to for a while (the API request meter between requests). It is rebuilt without waiting for a send, and is
    /// healthy again once the rebuilt producer goes an interval without a fatal error.
    /// </summary>
    [Fact]
    public void AFatalErrorReportedByTheErrorHandler_RebuildsAnIdleProducerAndClearsAfterAnInterval()
    {
        using var producer = Create(Working);

        producer.OnClientError(_built[0].Object, Fatal);

        Assert.True(SpinWait.SpinUntil(() => _built.Count == 2, TimeSpan.FromSeconds(5)));
        Assert.Equal(HealthStatus.Unhealthy, KafkaProducerHealth.Check().Status);
        _built[0].Verify(p => p.Dispose(), Times.Once);

        _time.Advance(RecoverableProducer<string, string>.RebuildInterval);

        Assert.Equal(HealthStatus.Healthy, KafkaProducerHealth.Check().Status);
        Assert.Equal(2, _built.Count);
    }

    [Fact]
    public void BuildRecoverable_InstallsTheErrorHandler()
    {
        var builder = new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = "localhost:1" });
        using var producer = builder.BuildRecoverable();

        Assert.Throws<InvalidOperationException>(() => builder.SetErrorHandler((_, _) => { }));
    }

    [Fact]
    public async Task ANonFatalError_KeepsTheProducer()
    {
        using var producer = Create(_ =>
        {
            var failing = new Mock<IProducer<string, string>>();
            failing.Setup(p => p.ProduceAsync(It.IsAny<string>(), It.IsAny<Message<string, string>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new ProduceException<string, string>(new Error(ErrorCode.TopicAuthorizationFailed),
                    new DeliveryResult<string, string>()));
            return failing;
        });

        await Assert.ThrowsAsync<ProduceException<string, string>>(() => Send(producer));

        Assert.Single(_built);
        Assert.Equal(HealthStatus.Healthy, KafkaProducerHealth.Check().Status);
    }

    [Fact]
    public async Task Disposing_ForgetsTheFatalStateAndStopsRebuilding()
    {
        var producer = Create(Failing);
        await Assert.ThrowsAsync<KafkaException>(() => Send(producer));
        await Assert.ThrowsAsync<KafkaException>(() => Send(producer));

        producer.Dispose();
        _time.Advance(RecoverableProducer<string, string>.RebuildInterval);

        Assert.Equal(HealthStatus.Healthy, KafkaProducerHealth.Check().Status);
        Assert.Equal(2, _built.Count);
        _built[^1].Verify(p => p.Dispose(), Times.Once);
    }

    /// <summary>A clock that moves only when told to, and fires the timers that fall due.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly object _gate = new();
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate) return _now;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            List<ManualTimer> due;
            lock (_gate)
            {
                _now += by;
                due = _timers.Where(timer => timer.Due <= _now).ToList();
                foreach (var timer in due) _timers.Remove(timer);
            }

            foreach (var timer in due) timer.Fire();
        }

        private sealed class ManualTimer(ManualTime time, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset Due { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (time._gate)
                {
                    time._timers.Remove(this);
                    if (dueTime == Timeout.InfiniteTimeSpan) return true;
                    Due = time._now + dueTime;
                    time._timers.Add(this);
                }

                return true;
            }

            public void Fire() => callback(state);

            public void Dispose()
            {
                lock (time._gate) time._timers.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}

/// <summary>Every producer in the services, libs and tools is built recoverable, so a fatal error does not stop it.</summary>
public sealed class RecoverableProducerConventionTests
{
    [Fact]
    public void EveryProducerBuilder_BuildsARecoverableProducer()
    {
        var root = RepositoryRoot();
        var missing = new List<string>();
        foreach (var directory in new[] { "services", "libs/src", "tools/src" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/tests/") || relative.Contains("/bin/") || relative.Contains("/obj/")) continue;

                var text = File.ReadAllText(file);
                var builders = Regex.Matches(text, @"new ProducerBuilder<").Count;
                var recoverable = Regex.Matches(text, @"\.BuildRecoverable\(\)").Count;
                if (builders > recoverable) missing.Add($"{relative}: {builders} builders, {recoverable} recoverable");
            }

        Assert.True(missing.Count == 0, "Producers built without BuildRecoverable():\n" + string.Join("\n", missing));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Sentinel.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Sentinel.sln not found above the tests.");
    }
}
