using System.Collections.Concurrent;
using AlertOrchestrator.Application.Interfaces.Messaging;
using AlertOrchestrator.Application.Services;
using AlertOrchestrator.Domain.Aggregates;
using AlertOrchestrator.Domain.ValueObjects;
using AlertOrchestrator.Infrastructure.Messaging.Outbox;
using AlertOrchestrator.Infrastructure.Persistence;
using AlertOrchestrator.Infrastructure.Persistence.Repositories;
using AlertOrchestrator.IntegrationTests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlertOrchestrator.IntegrationTests.Persistence;

/// <summary>Transactional outbox of the alert-orchestrator (ADR-0014) on PostgreSQL 15.5 with the real schema.</summary>
public sealed class OutboxTests : IClassFixture<AlertOrchestratorPostgresFixture>, IClassFixture<AlertOrchestratorApiFactory>
{
    private readonly AlertOrchestratorPostgresFixture _database;
    private readonly AlertOrchestratorApiFactory _factory;

    public OutboxTests(AlertOrchestratorPostgresFixture database, AlertOrchestratorApiFactory factory)
    {
        _database = database;
        _factory = factory;
    }

    private static AlertWindow NewWindow(string? region = null) =>
        AlertWindow.Open(region ?? $"region-{Guid.NewGuid():N}", RiskType.Flood, "tenant-a", 0.7, TimeSpan.FromHours(1));

    private PostgreSqlAlertWindowRepository Repository(AlertOrchestratorDbContext context) =>
        new(context, NullLogger<PostgreSqlAlertWindowRepository>.Instance);

    private async Task<List<OutboxMessage>> MessagesForAsync(string topic)
    {
        await using var context = _database.CreateContext();
        return await context.OutboxMessages.AsNoTracking().Where(m => m.Topic == topic)
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync();
    }

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddDbContext<AlertOrchestratorDbContext>(o => o.UseNpgsql(_database.ConnectionString));
        return services.BuildServiceProvider();
    }

    private static OutboxRelayHostedService Relay(ServiceProvider services, IOutboxTransport transport) =>
        new(services.GetRequiredService<IServiceScopeFactory>(), transport, TimeSpan.FromSeconds(1), 50,
            TimeSpan.FromDays(7), NullLogger<OutboxRelayHostedService>.Instance);

    private async Task StageAsync(string topic, int count)
    {
        await using var context = _database.CreateContext();
        var writer = new OutboxWriter(context);
        for (var i = 0; i < count; i++)
        {
            writer.Stage(topic, $"key-{i}", new { Sequence = i });
            // Distinct creation times keep the expected order deterministic.
            await context.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task StagedMessage_IsCommittedWithTheWindow()
    {
        var topic = $"topic-{Guid.NewGuid():N}";
        var window = NewWindow();

        await using (var context = _database.CreateContext())
        {
            new OutboxWriter(context).Stage(topic, "key", new { WindowId = window.Id });
            await Repository(context).AddAsync(window);
        }

        var message = Assert.Single(await MessagesForAsync(topic));
        Assert.Contains(window.Id.ToString(), message.Payload);
        Assert.Null(message.ProcessedAt);
        await using var check = _database.CreateContext();
        Assert.NotNull(await check.AlertWindows.FindAsync(window.Id));
    }

    [Fact]
    public async Task FailedSave_CommitsNeitherTheWindowNorItsMessages()
    {
        var topic = $"topic-{Guid.NewGuid():N}";
        // alert_windows.region is varchar(100): the insert fails inside the database.
        var window = NewWindow(new string('x', 150));

        await using (var context = _database.CreateContext())
        {
            new OutboxWriter(context).Stage(topic, "key", new { WindowId = window.Id });
            await Assert.ThrowsAnyAsync<DbUpdateException>(() => Repository(context).AddAsync(window));
        }

        Assert.Empty(await MessagesForAsync(topic));
    }

    [Fact]
    public async Task Relay_SendsPendingMessagesInOrderAndMarksThem()
    {
        var topic = $"topic-{Guid.NewGuid():N}";
        await StageAsync(topic, 3);
        var transport = new RecordingTransport(topic);
        await using var services = Services();
        var relay = Relay(services, transport);

        while (await relay.RelayBatchAsync(CancellationToken.None) > 0)
        {
        }

        Assert.Equal(["key-0", "key-1", "key-2"], transport.Sent.Select(m => m.Key).ToArray());
        Assert.All(await MessagesForAsync(topic), m => Assert.NotNull(m.ProcessedAt));

        // A later pass sends nothing again.
        await relay.RelayBatchAsync(CancellationToken.None);
        Assert.Equal(3, transport.Sent.Count);
    }

    [Fact]
    public async Task Relay_WhenASendFails_KeepsItAndTheRestPendingInOrder()
    {
        var topic = $"topic-{Guid.NewGuid():N}";
        await StageAsync(topic, 3);
        var transport = new RecordingTransport(topic, failKey: "key-1");
        await using var services = Services();
        var relay = Relay(services, transport);

        await relay.RelayBatchAsync(CancellationToken.None);

        var messages = await MessagesForAsync(topic);
        Assert.NotNull(messages[0].ProcessedAt);
        Assert.Null(messages[1].ProcessedAt);
        Assert.Null(messages[2].ProcessedAt);

        transport.FailKey = null;
        while (await relay.RelayBatchAsync(CancellationToken.None) > 0)
        {
        }

        Assert.Equal(["key-0", "key-1", "key-2"], transport.Sent.Select(m => m.Key).ToArray());
    }

    [Fact]
    public async Task ConcurrentRelays_NeverSendTheSameMessageTwice()
    {
        var topic = $"topic-{Guid.NewGuid():N}";
        await StageAsync(topic, 20);
        var transport = new RecordingTransport(topic, delay: TimeSpan.FromMilliseconds(20));
        await using var services = Services();
        var first = Relay(services, transport);
        var second = Relay(services, transport);

        async Task DrainAsync(OutboxRelayHostedService relay)
        {
            while (await relay.RelayBatchAsync(CancellationToken.None) > 0)
            {
            }
        }

        await Task.WhenAll(DrainAsync(first), DrainAsync(second));

        Assert.Equal(20, transport.Sent.Count);
        Assert.Equal(20, transport.Sent.Select(m => m.Id).Distinct().Count());
        Assert.All(await MessagesForAsync(topic), m => Assert.NotNull(m.ProcessedAt));
    }

    [Fact]
    public void WithPostgreSql_PublishingPortsStageInTheOutbox()
    {
        using var factory = _factory.WithWebHostBuilder(builder => builder
            .UseSetting("Database:UsePostgreSql", "true")
            .UseSetting("Database:PostgreSqlConnectionString", _database.ConnectionString));
        using var scope = factory.Services.CreateScope();

        // The test factory replaces IEventPublisher with a recorder, so the event port is not checked here.
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<OutboxWriter>());
        Assert.IsType<OutboxCommandPublisher>(scope.ServiceProvider.GetRequiredService<ICommandPublisher>());
        Assert.IsType<OutboxTenantUsagePublisher>(scope.ServiceProvider.GetRequiredService<ITenantUsagePublisher>());
        Assert.IsType<OutboxReportingEventPublisher>(
            scope.ServiceProvider.GetRequiredService<IReportingEventPublisher>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<TriggeredAlertReporter>());
    }

    /// <summary>Records the messages of one topic; the other tests' messages share the table.</summary>
    private sealed class RecordingTransport(string topic, string? failKey = null, TimeSpan? delay = null)
        : IOutboxTransport
    {
        private readonly ConcurrentQueue<OutboxMessage> _sent = new();

        public string? FailKey { get; set; } = failKey;

        public IReadOnlyList<OutboxMessage> Sent => _sent.ToList();

        public async Task SendAsync(OutboxMessage message, CancellationToken cancellationToken)
        {
            if (delay is { } wait)
                await Task.Delay(wait, cancellationToken);
            if (message.Topic != topic)
                return;
            if (message.Key == FailKey)
                throw new InvalidOperationException("The broker refused the message.");
            _sent.Enqueue(message);
        }
    }
}
