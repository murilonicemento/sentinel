using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TenantsBilling.Application.Auditing;
using TenantsBilling.Application.Persistence;
using TenantsBilling.Application.Services;
using TenantsBilling.Domain.Aggregates;
using TenantsBilling.Domain.Enums;
using TenantsBilling.Domain.Events;
using TenantsBilling.Domain.Repositories;
using TenantsBilling.Infrastructure.Messaging.Outbox;
using TenantsBilling.Infrastructure.Persistence;
using TenantsBilling.Infrastructure.Persistence.Repositories;
using TenantsBilling.IntegrationTests.Support;
using Sentinel.Auditing;

namespace TenantsBilling.IntegrationTests.Persistence;

/// <summary>Transactional outbox of tenants-billing (ADR-0014) on PostgreSQL 15.5 with the real schema.</summary>
public sealed class OutboxTests : IClassFixture<TenantsBillingPostgresFixture>, IClassFixture<TenantsBillingApiFactory>
{
    private const string EventsTopic = "tenants-billing-events";
    private const string AuditTopic = "audit-events";

    private readonly TenantsBillingPostgresFixture _database;
    private readonly TenantsBillingApiFactory _factory;

    public OutboxTests(TenantsBillingPostgresFixture database, TenantsBillingApiFactory factory)
    {
        _database = database;
        _factory = factory;
    }

    private static TenantManagementService Service(TenantsBillingDbContext context,
        ITenantRepository? tenants = null, IAuditEventPublisher? audit = null)
    {
        var outbox = new OutboxWriter(context);
        return new TenantManagementService(tenants ?? new PostgresTenantRepository(context),
            new PostgresPlanRepository(context), new OutboxTenantEventPublisher(outbox, EventsTopic),
            new PostgresTenantUsageRepository(context), audit ?? new OutboxAuditEventPublisher(outbox, AuditTopic),
            new SystemActor(), new EfUnitOfWork(context));
    }

    private async Task<Plan> SeedPlanAsync()
    {
        var plan = new Plan(Guid.NewGuid(), $"plan-{Guid.NewGuid():N}", 100, 100, 100, 100);
        await using var context = _database.CreateContext();
        await new PostgresPlanRepository(context).AddAsync(plan);
        return plan;
    }

    private async Task<Tenant> CreateTenantAsync(Plan plan)
    {
        await using var context = _database.CreateContext();
        return await Service(context).CreateTenantAsync(new CreateTenantCommand($"tenant-{Guid.NewGuid():N}", plan.Id,
            "sp", "America/Sao_Paulo"));
    }

    private async Task<List<OutboxMessage>> MessagesAboutAsync(Guid tenantId)
    {
        await using var context = _database.CreateContext();
        var id = tenantId.ToString();
        return (await context.OutboxMessages.AsNoTracking().OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync())
            .Where(m => m.Payload.Contains(id, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    [Fact]
    public async Task CreateTenant_CommitsTheTenantWithItsEventAndAudit()
    {
        var tenant = await CreateTenantAsync(await SeedPlanAsync());

        var messages = await MessagesAboutAsync(tenant.Id);
        Assert.Equal([EventsTopic, AuditTopic], messages.Select(m => m.Topic).ToArray());
        Assert.Contains("TenantCreated", messages[0].Payload);
        Assert.Equal(tenant.Id.ToString(), messages[1].Key);
        Assert.Null(messages[0].Key);
    }

    [Fact]
    public async Task CreateTenant_WhenAPublishFailsAfterTheSave_CommitsNeitherTheTenantNorItsMessages()
    {
        var plan = await SeedPlanAsync();
        var name = $"tenant-{Guid.NewGuid():N}";

        await using (var context = _database.CreateContext())
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Service(context, audit: new FailingAudit()).CreateTenantAsync(new CreateTenantCommand(name, plan.Id)));

        await using var check = _database.CreateContext();
        Assert.False(await check.Tenants.AnyAsync(t => t.Name == name));
        Assert.DoesNotContain(await check.OutboxMessages.AsNoTracking().ToListAsync(), m => m.Payload.Contains(name));
    }

    [Fact]
    public async Task ChangeStatus_CommitsTheStatusWithItsEventAndAudit()
    {
        var tenant = await CreateTenantAsync(await SeedPlanAsync());

        await using (var context = _database.CreateContext())
            await Service(context).ChangeStatusAsync(tenant.Id, TenantStatus.Suspended);

        var messages = await MessagesAboutAsync(tenant.Id);
        Assert.Equal(4, messages.Count);
        Assert.Contains("TenantSuspended", messages[2].Payload);
        Assert.Contains("TenantUpdated", messages[3].Payload);
        await using var check = _database.CreateContext();
        Assert.Equal((int)TenantStatus.Suspended, (await check.Tenants.FindAsync(tenant.Id))!.Status);
    }

    [Fact]
    public async Task ChangeStatus_WhenAnotherRequestChangedItFirst_CommitsNoMessage()
    {
        var tenant = await CreateTenantAsync(await SeedPlanAsync());

        await using (var context = _database.CreateContext())
        {
            var racing = new StatusChangedAfterRead(new PostgresTenantRepository(context), _database.ConnectionString);
            await Assert.ThrowsAnyAsync<Exception>(() =>
                Service(context, racing).ChangeStatusAsync(tenant.Id, TenantStatus.Suspended));
        }

        Assert.Equal(2, (await MessagesAboutAsync(tenant.Id)).Count);
    }

    [Fact]
    public async Task UsageReachingTheSoftLimit_CommitsTheQuotaEventWithTheUsage_Once()
    {
        var tenant = await CreateTenantAsync(await SeedPlanAsync());
        var sourceEventId = Guid.NewGuid().ToString();

        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using var context = _database.CreateContext();
            await Service(context).RegisterUsageAsync(tenant.Id, 85, 0, 0, 0, sourceEventId);
        }

        var quota = (await MessagesAboutAsync(tenant.Id)).Where(m => m.Payload.Contains("TenantQuotaSoftLimitReached"));
        Assert.Single(quota);
    }

    [Fact]
    public async Task Relay_SendsPendingMessagesInOrder_AndKeepsAFailedOnePending()
    {
        var tenant = await CreateTenantAsync(await SeedPlanAsync());
        var transport = new RecordingTransport(tenant.Id.ToString(), failTopic: AuditTopic);
        await using var services = Services();
        var relay = Relay(services, transport);

        while (await relay.RelayBatchAsync(CancellationToken.None) > 0)
        {
        }

        var messages = await MessagesAboutAsync(tenant.Id);
        Assert.NotNull(messages[0].ProcessedAt);
        Assert.Null(messages[1].ProcessedAt);

        transport.FailTopic = null;
        while (await relay.RelayBatchAsync(CancellationToken.None) > 0)
        {
        }

        Assert.Equal([EventsTopic, AuditTopic], transport.Sent.Select(m => m.Topic).ToArray());
        Assert.All(await MessagesAboutAsync(tenant.Id), m => Assert.NotNull(m.ProcessedAt));
    }

    [Fact]
    public void WithPostgreSql_TheOutboxAndTheTransactionalUnitOfWorkAreRegistered()
    {
        using var factory = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting("ConnectionStrings:TenantsBillingDatabase", _database.ConnectionString));
        using var scope = factory.Services.CreateScope();

        // The factory swaps both publishers for no-ops, so the outbox wiring is checked through what they depend on.
        Assert.IsType<EfUnitOfWork>(scope.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<OutboxWriter>());
        Assert.IsType<KafkaOutboxTransport>(scope.ServiceProvider.GetRequiredService<IOutboxTransport>());
    }

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddDbContext<TenantsBillingDbContext>(o => o.UseNpgsql(_database.ConnectionString));
        return services.BuildServiceProvider();
    }

    private static OutboxRelayHostedService Relay(ServiceProvider services, IOutboxTransport transport) =>
        new(services.GetRequiredService<IServiceScopeFactory>(), transport, TimeSpan.FromSeconds(1), 50,
            TimeSpan.FromDays(7), NullLogger<OutboxRelayHostedService>.Instance);

    private sealed class SystemActor : ICurrentActor
    {
        public AuditActor Get() => TenantAuditEvents.SystemActor;
    }

    private sealed class FailingAudit : IAuditEventPublisher
    {
        public Task PublishAsync(AuditEventEnvelope auditEvent, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The audit event could not be built.");
    }

    /// <summary>Another request suspends the tenant between this request's read and its write.</summary>
    private sealed class StatusChangedAfterRead(ITenantRepository inner, string connectionString) : ITenantRepository
    {
        public async Task<Tenant?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var tenant = await inner.GetByIdAsync(id, cancellationToken);
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("UPDATE tenants SET status = @status WHERE id = @id", connection);
            command.Parameters.AddWithValue("status", (int)TenantStatus.Canceled);
            command.Parameters.AddWithValue("id", id);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return tenant;
        }

        public Task<Tenant?> GetByNameAsync(string name, CancellationToken cancellationToken = default) =>
            inner.GetByNameAsync(name, cancellationToken);

        public Task AddAsync(Tenant tenant, CancellationToken cancellationToken = default) =>
            inner.AddAsync(tenant, cancellationToken);

        public Task UpdateAsync(Tenant tenant, CancellationToken cancellationToken = default) =>
            inner.UpdateAsync(tenant, cancellationToken);

        public Task<bool> UpdateStatusAsync(Tenant tenant, TenantStatus expectedStatus,
            CancellationToken cancellationToken = default) =>
            inner.UpdateStatusAsync(tenant, expectedStatus, cancellationToken);

        public Task<PagedList<Tenant>> ListAsync(IReadOnlyCollection<Guid>? tenantIds, TenantStatus? status, int page,
            int pageSize, CancellationToken cancellationToken = default) =>
            inner.ListAsync(tenantIds, status, page, pageSize, cancellationToken);
    }

    /// <summary>Records the messages that mention one tenant; other tests' messages share the table.</summary>
    private sealed class RecordingTransport(string tenantId, string? failTopic = null) : IOutboxTransport
    {
        private readonly ConcurrentQueue<OutboxMessage> _sent = new();

        public string? FailTopic { get; set; } = failTopic;

        public IReadOnlyList<OutboxMessage> Sent => _sent.ToList();

        public Task SendAsync(OutboxMessage message, CancellationToken cancellationToken)
        {
            if (!message.Payload.Contains(tenantId, StringComparison.OrdinalIgnoreCase))
                return Task.CompletedTask;
            if (message.Topic == FailTopic)
                throw new InvalidOperationException("The broker refused the message.");
            _sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }
}
