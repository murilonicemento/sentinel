using Confluent.Kafka;
using Sentinel.Messaging.Reliability;

namespace Sentinel.Messaging;

/// <summary>
/// A producer that replaces itself after a fatal error. librdkafka marks some errors of idempotent producers as fatal
/// (for example <c>CLUSTER_AUTHORIZATION_FAILED</c> when asking for a producer id): the producer then refuses every
/// message until it is disposed, and a service that keeps it publishes nothing until it restarts. librdkafka reports
/// the fatal state through the client's error handler (which <see cref="RecoverableProducerExtensions.BuildRecoverable"/>
/// installs); the failed deliveries carry the cause's code without <see cref="Error.IsFatal"/>. This wrapper builds a
/// new producer from the same builder after a fatal error (the first time at once, then at most once per
/// <see cref="RebuildInterval"/>, on a timer, so an idle producer recovers too) and rethrows the error of a send, so the
/// caller retries as it already does (outbox, consumer retry, next flush). <see cref="KafkaProducerHealth"/> reports the
/// producer from its fatal error until a send succeeds or a rebuilt producer goes a whole interval without one, so the
/// readiness check fails meanwhile. Nothing is rebuilt or disposed on a librdkafka thread (error handler, delivery
/// report): disposing a producer from its own callback would block.
/// </summary>
public sealed class RecoverableProducer<TKey, TValue> : IProducer<TKey, TValue>
{
    /// <summary>The shortest time between two rebuilds, so a fatal cause that persists does not rebuild per message.</summary>
    public static readonly TimeSpan RebuildInterval = TimeSpan.FromSeconds(5);

    private readonly Func<IProducer<TKey, TValue>> _build;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private IProducer<TKey, TValue> _inner;
    private IProducer<TKey, TValue>? _fatalClient;
    private DateTimeOffset? _rebuiltAt;
    private ITimer? _timer;
    private bool _disposed;

    public RecoverableProducer(Func<IProducer<TKey, TValue>> build, TimeProvider? time = null)
    {
        _build = build;
        _time = time ?? TimeProvider.System;
        _inner = build();
    }

    private IProducer<TKey, TValue> Current
    {
        get { lock (_gate) return _inner; }
    }

    public Handle Handle => Current.Handle;

    public string Name => Current.Name;

    public async Task<DeliveryResult<TKey, TValue>> ProduceAsync(string topic, Message<TKey, TValue> message,
        CancellationToken cancellationToken = default)
    {
        var producer = Current;
        try
        {
            var result = await producer.ProduceAsync(topic, message, cancellationToken);
            KafkaProducerHealth.Succeeded(this);
            return result;
        }
        catch (KafkaException exception) when (exception.Error.IsFatal || IsFatal(producer))
        {
            Recover(producer, exception.Error);
            throw;
        }
    }

    public async Task<DeliveryResult<TKey, TValue>> ProduceAsync(TopicPartition topicPartition,
        Message<TKey, TValue> message, CancellationToken cancellationToken = default)
    {
        var producer = Current;
        try
        {
            var result = await producer.ProduceAsync(topicPartition, message, cancellationToken);
            KafkaProducerHealth.Succeeded(this);
            return result;
        }
        catch (KafkaException exception) when (exception.Error.IsFatal || IsFatal(producer))
        {
            Recover(producer, exception.Error);
            throw;
        }
    }

    public void Produce(string topic, Message<TKey, TValue> message,
        Action<DeliveryReport<TKey, TValue>>? deliveryHandler = null) =>
        Guard(producer => producer.Produce(topic, message, Track(producer, deliveryHandler)));

    public void Produce(TopicPartition topicPartition, Message<TKey, TValue> message,
        Action<DeliveryReport<TKey, TValue>>? deliveryHandler = null) =>
        Guard(producer => producer.Produce(topicPartition, message, Track(producer, deliveryHandler)));

    public int Poll(TimeSpan timeout) => Current.Poll(timeout);

    public int Flush(TimeSpan timeout) => Current.Flush(timeout);

    public void Flush(CancellationToken cancellationToken = default) => Current.Flush(cancellationToken);

    public void InitTransactions(TimeSpan timeout) => Current.InitTransactions(timeout);

    public void BeginTransaction() => Current.BeginTransaction();

    public void CommitTransaction(TimeSpan timeout) => Current.CommitTransaction(timeout);

    public void CommitTransaction() => Current.CommitTransaction();

    public void AbortTransaction(TimeSpan timeout) => Current.AbortTransaction(timeout);

    public void AbortTransaction() => Current.AbortTransaction();

    public void SendOffsetsToTransaction(IEnumerable<TopicPartitionOffset> offsets,
        IConsumerGroupMetadata groupMetadata, TimeSpan timeout) =>
        Current.SendOffsetsToTransaction(offsets, groupMetadata, timeout);

    public int AddBrokers(string brokers) => Current.AddBrokers(brokers);

    public void SetSaslCredentials(string username, string password) =>
        Current.SetSaslCredentials(username, password);

    public void Dispose()
    {
        IProducer<TKey, TValue> producer;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            producer = _inner;
            _timer?.Dispose();
        }

        KafkaProducerHealth.Forget(this);
        producer.Dispose();
    }

    private void Guard(Action<IProducer<TKey, TValue>> produce)
    {
        var producer = Current;
        try
        {
            produce(producer);
        }
        catch (KafkaException exception) when (exception.Error.IsFatal || IsFatal(producer))
        {
            Recover(producer, exception.Error);
            throw;
        }
    }

    private Action<DeliveryReport<TKey, TValue>>? Track(IProducer<TKey, TValue> producer,
        Action<DeliveryReport<TKey, TValue>>? deliveryHandler) => report =>
    {
        if (report.Error.IsFatal || (report.Error.IsError && IsFatal(producer)))
            ThreadPool.QueueUserWorkItem(_ => Recover(producer, report.Error));
        else if (!report.Error.IsError) KafkaProducerHealth.Succeeded(this);
        deliveryHandler?.Invoke(report);
    };

    /// <summary>The client's error handler: a fatal error marks the client and asks for a rebuild off this thread.</summary>
    internal void OnClientError(IProducer<TKey, TValue> client, Error error)
    {
        if (!error.IsFatal) return;
        ThreadPool.QueueUserWorkItem(_ => Recover(client, error));
    }

    private bool IsFatal(IProducer<TKey, TValue> producer)
    {
        lock (_gate) return ReferenceEquals(_fatalClient, producer);
    }

    private void Recover(IProducer<TKey, TValue> failed, Error error)
    {
        KafkaProducerHealth.Failed(this, failed.Name, error);
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_inner, failed)) return;
            _fatalClient = failed;
        }

        Rebuild(failed);
    }

    private void Rebuild(IProducer<TKey, TValue> failed)
    {
        IProducer<TKey, TValue> replaced;
        lock (_gate)
        {
            // Another caller already replaced it, or the producer is being disposed.
            if (_disposed || !ReferenceEquals(_inner, failed)) return;

            var now = _time.GetUtcNow();
            if (_rebuiltAt is { } last && now - last < RebuildInterval)
            {
                // Too soon after the last rebuild: the timer rebuilds it when the interval ends.
                Schedule(last + RebuildInterval - now);
                return;
            }

            _rebuiltAt = now;
            Schedule(RebuildInterval);
            try
            {
                _inner = _build();
            }
            catch (Exception)
            {
                // Building only fails on invalid configuration, which the first build already checked; keep the failed
                // producer, and the timer tries again.
                return;
            }

            replaced = failed;
            _fatalClient = null;
        }

        MessagingMetrics.ProducerRebuilt();
        replaced.Dispose();
    }

    // Under _gate. One timer at a time: it rebuilds a producer that is still fatal, or clears the health of one that
    // went the whole interval without a fatal error.
    private void Schedule(TimeSpan due)
    {
        _timer?.Dispose();
        _timer = _time.CreateTimer(_ => OnTimer(), null, due, Timeout.InfiniteTimeSpan);
    }

    private void OnTimer()
    {
        IProducer<TKey, TValue> current;
        bool fatal;
        lock (_gate)
        {
            if (_disposed) return;
            current = _inner;
            fatal = ReferenceEquals(_fatalClient, current);
        }

        if (fatal) Rebuild(current);
        else KafkaProducerHealth.Succeeded(this);
    }
}

/// <summary>Builds producers that replace themselves after a fatal error.</summary>
public static class RecoverableProducerExtensions
{
    /// <summary>
    /// Builds a <see cref="RecoverableProducer{TKey,TValue}"/>: every rebuild calls <see cref="ProducerBuilder{TKey,TValue}.Build"/>
    /// on this builder again, with the same configuration and handlers. It sets the builder's error handler, which
    /// reports the fatal state, so the builder must not have one (Confluent.Kafka refuses a second one at startup).
    /// </summary>
    public static IProducer<TKey, TValue> BuildRecoverable<TKey, TValue>(this ProducerBuilder<TKey, TValue> builder)
    {
        RecoverableProducer<TKey, TValue>? recoverable = null;
        builder.SetErrorHandler((client, error) => recoverable?.OnClientError(client, error));
        recoverable = new RecoverableProducer<TKey, TValue>(builder.Build);
        return recoverable;
    }
}
