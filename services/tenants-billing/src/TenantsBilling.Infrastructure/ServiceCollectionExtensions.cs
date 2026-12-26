using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TenantsBilling.Application.Persistence;
using TenantsBilling.Domain.Events;
using TenantsBilling.Domain.Repositories;
using TenantsBilling.Infrastructure.HostedServices;
using TenantsBilling.Infrastructure.InMemory;
using TenantsBilling.Infrastructure.Messaging;
using TenantsBilling.Infrastructure.Messaging.Outbox;
using TenantsBilling.Infrastructure.Persistence;
using TenantsBilling.Infrastructure.Persistence.Repositories;
using Sentinel.Auditing;
using Sentinel.Messaging;

namespace TenantsBilling.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddTenantsBillingInfrastructure(
        this IServiceCollection services,
        string? connectionString,
        string kafkaBootstrapServers,
        string kafkaTopic,
        bool usePostgres = true,
        string auditTopic = "audit-events",
        OutboxOptions? outbox = null)
    {
        outbox ??= new OutboxOptions();

        if (usePostgres && !string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddDbContext<TenantsBillingDbContext>(options =>
                options.UseNpgsql(connectionString));

            services.AddScoped<ITenantRepository, PostgresTenantRepository>();
            services.AddScoped<IPlanRepository, PostgresPlanRepository>();
            services.AddScoped<ITenantUsageRepository, PostgresTenantUsageRepository>();

            // Transactional outbox (ADR-0014): the ports stage messages that commit with the change, and the relay
            // sends them to Kafka.
            services.AddScoped<IUnitOfWork, EfUnitOfWork>();
            services.AddScoped<OutboxWriter>();
            services.AddScoped<ITenantEventPublisher>(sp =>
                new OutboxTenantEventPublisher(sp.GetRequiredService<OutboxWriter>(), kafkaTopic));
            services.AddScoped<IAuditEventPublisher>(sp =>
                new OutboxAuditEventPublisher(sp.GetRequiredService<OutboxWriter>(), auditTopic));
            services.AddSingleton<IOutboxTransport>(_ => new KafkaOutboxTransport(kafkaBootstrapServers));
            services.AddHostedService(sp => new OutboxRelayHostedService(
                sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<IOutboxTransport>(),
                outbox.Interval, outbox.BatchSize, outbox.Retention,
                sp.GetRequiredService<ILogger<OutboxRelayHostedService>>()));
        }
        else
        {
            services.AddSingleton<ITenantRepository, InMemoryTenantRepository>();
            services.AddSingleton<IPlanRepository, InMemoryPlanRepository>();
            services.AddSingleton<ITenantUsageRepository, InMemoryTenantUsageRepository>();
            services.AddSingleton<IUnitOfWork, InMemoryUnitOfWork>();
            services.AddSingleton<IProducer<Null, string>>(_ =>
                new ProducerBuilder<Null, string>(new ProducerConfig { BootstrapServers = kafkaBootstrapServers }.WithSentinelSecurity())
                    .BuildRecoverable());
            services.AddSingleton<ITenantEventPublisher>(sp =>
                new KafkaTenantEventPublisher(sp.GetRequiredService<IProducer<Null, string>>(), kafkaTopic));
            services.AddSingleton<IAuditEventPublisher>(_ =>
                new KafkaAuditEventPublisher(kafkaBootstrapServers, auditTopic));
        }

        services.AddHostedService<TenantUsageEventConsumerHostedService>();
        services.AddHostedService<TenantDeadLetterConsumerHostedService>();

        return services;
    }
}
