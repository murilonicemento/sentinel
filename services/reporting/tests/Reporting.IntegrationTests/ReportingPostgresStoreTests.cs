using Elastic.Clients.Elasticsearch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Reporting.Domain.Entities;
using Reporting.Infrastructure.Persistence;
using Reporting.IntegrationTests.Support;
using StackExchange.Redis;

namespace Reporting.IntegrationTests;

/// <summary>PostgreSQL is the authoritative store of the reporting (ADR-0013, REP-10).</summary>
public sealed class ReportingPostgresStoreTests : IClassFixture<ReportingDatabase>, IDisposable
{
    private readonly ReportingDatabase _database;
    private readonly NpgsqlDataSource _dataSource;

    public ReportingPostgresStoreTests(ReportingDatabase database)
    {
        _database = database;
        _dataSource = NpgsqlDataSource.Create(database.ConnectionString);
    }

    public void Dispose() => _dataSource.Dispose();

    private static ReportingEvent Event(string tenantId, DateTime timestamp, string? eventId = null) => new(
        eventId ?? $"evt-{Guid.NewGuid():N}", "AlertTriggered", tenantId, "sp", "HIGH", "none", 0.9, "triggered",
        timestamp);

    [Fact]
    public async Task Schema_CanBeAppliedAgainOnAnExistingDatabase()
    {
        await _database.ApplySchemaAsync();
    }

    [Fact]
    public async Task Store_WritesEachEventOnce_AndReadsOnlyTheTenantsEventsInTimeOrder()
    {
        var store = new PostgreSqlReportingRepository(_dataSource);
        var tenant = $"tenant-{Guid.NewGuid():N}";
        var later = Event(tenant, new DateTime(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc));
        var earlier = Event(tenant, new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc));

        await store.ProcessEventAsync(later);
        await store.ProcessEventAsync(later);
        await store.ProcessEventAsync(earlier);
        await store.ProcessEventAsync(Event($"other-{Guid.NewGuid():N}", DateTime.UtcNow));

        var events = await store.GetEventsForTenantAsync(tenant);

        Assert.Equal([earlier.EventId, later.EventId], events.Select(e => e.EventId).ToArray());
        Assert.All(events, e => Assert.Equal(DateTimeKind.Utc, e.Timestamp.Kind));
    }

    [Fact]
    public async Task AuditRepository_RecordsPartitionAndOffset()
    {
        var repository = new ReportingAuditRepository(_dataSource);
        var eventId = $"evt-{Guid.NewGuid():N}";

        await repository.SaveAsync(new ReportingEventProcessingAudit(eventId, "reporting-events", 2, 41, "Success", 1,
            null, DateTime.UtcNow));

        Assert.Equal(1, await _database.CountAsync(
            "SELECT count(*) FROM reporting_event_audits WHERE event_id = @id AND message_partition = 2 AND message_offset = 41",
            ("id", eventId)));
    }

    [Fact]
    public async Task Repository_WithElasticsearchAndRedisDown_StillPersistsAndReadsFromPostgres()
    {
        var elastic = new ElasticsearchClient(new ElasticsearchClientSettings(new Uri("http://127.0.0.1:1"))
            .RequestTimeout(TimeSpan.FromSeconds(2)));
        var cache = new Mock<IDatabase>();
        cache.SetReturnsDefault<Task<RedisValue>>(Task.FromException<RedisValue>(
            new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down")));
        cache.SetReturnsDefault<Task<bool>>(Task.FromException<bool>(
            new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down")));
        var configuration = new ConfigurationBuilder().Build();
        var repository = new ReportingRepository(new PostgreSqlReportingRepository(_dataSource), elastic, cache.Object,
            configuration, NullLogger<ReportingRepository>.Instance);
        var tenant = $"tenant-{Guid.NewGuid():N}";
        var reportingEvent = Event(tenant, DateTime.UtcNow);

        await repository.ProcessEventAsync(reportingEvent);
        var events = await repository.GetEventsForTenantAsync(tenant);

        Assert.Equal(reportingEvent.EventId, Assert.Single(events).EventId);
    }

    [Fact]
    public async Task Repository_WhenPostgresIsUnavailable_FailsInsteadOfFallingBack()
    {
        await using var unreachable = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=1;Database=reporting;Username=postgres;Timeout=2");
        var repository = new ReportingRepository(new PostgreSqlReportingRepository(unreachable),
            new ElasticsearchClient(new ElasticsearchClientSettings(new Uri("http://127.0.0.1:1"))),
            Mock.Of<IDatabase>(), new ConfigurationBuilder().Build(), NullLogger<ReportingRepository>.Instance);

        await Assert.ThrowsAnyAsync<NpgsqlException>(() =>
            repository.ProcessEventAsync(Event("tenant-a", DateTime.UtcNow)));
    }
}
