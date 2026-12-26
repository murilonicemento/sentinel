using ChannelsService.Application.Interfaces;
using ChannelsService.Application.Interfaces.Services;
using ChannelsService.Application.Services;
using ChannelsService.Infrastructure.HostedServices;
using ChannelsService.Infrastructure.Messaging;
using ChannelsService.Infrastructure.Observability;
using ChannelsService.Infrastructure.Options;
using ChannelsService.Infrastructure.Persistence;
using ChannelsService.Infrastructure.Persistence.Repositories;
using ChannelsService.Infrastructure.Providers;
using ChannelsService.Infrastructure.Services;
using ChannelsService.Infrastructure.Settings;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.Auditing;
using Sentinel.Security;
using Sentinel.Messaging;

namespace ChannelsService.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddChannelsServiceInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddHttpClient();

        return services
            .AddDatabases(configuration)
            .AddOptions(configuration)
            .AddProviders()
            .AddPublishers(configuration)
            .AddServices(configuration);
    }

    private static IServiceCollection AddDatabases(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("ChannelsServiceDatabase");
        var redisConnection = configuration["Redis:Configuration"];

        return services
            .AddDbContext<ChannelsServiceDbContext>(options => options.UseNpgsql(connectionString))
            .AddScoped<IDeliveryRepository, PostgresDeliveryRepository>()
            .AddStackExchangeRedisCache(options => options.Configuration = redisConnection)
            .AddSingleton<ConfigurationTenantChannelSettingsProvider>()
            .AddSingleton<ITenantChannelSettingsProvider, RedisTenantChannelSettingsProvider>();
    }

    private static IServiceCollection AddOptions(this IServiceCollection services, IConfiguration configuration) =>
        services
            .Configure<ChannelProviderSettings<PushProviderOptions>>(
                configuration.GetSection("ChannelsService:Providers:Push"))
            .Configure<ChannelProviderSettings<SirenProviderOptions>>(
                configuration.GetSection("ChannelsService:Providers:Siren"))
            .Configure<ChannelProviderSettings<MqttProviderOptions>>(
                configuration.GetSection("ChannelsService:Providers:MQTT"))
            .Configure<ChannelProviderSettings<SendGridProviderOptions>>(
                configuration.GetSection("ChannelsService:Providers:Email"))
            .Configure<ChannelProviderSettings<TwilioProviderOptions>>(
                configuration.GetSection("ChannelsService:Providers:Sms"))
            .Configure<ChannelProviderSettings<TwilioProviderOptions>>(
                configuration.GetSection("ChannelsService:Providers:WhatsApp"))
            .Configure<ChannelsServiceInfrastructureOptions>(
                configuration.GetSection("Services"));

    private static IServiceCollection AddProviders(this IServiceCollection services) =>
        services
            .AddScoped<IChannelProvider, WhatsAppChannelProvider>()
            .AddScoped<IChannelProvider, PushChannelProvider>()
            .AddScoped<IChannelProvider, SirenChannelProvider>()
            .AddSingleton<IChannelProvider, SendGridEmailChannelProvider>()
            .AddSingleton<IChannelProvider, TwilioSmsChannelProvider>()
            .AddSingleton<IChannelProvider, TwilioWhatsAppChannelProvider>()
            .AddSingleton<IChannelProvider, MqttChannelProvider>();

    private static IServiceCollection AddPublishers(this IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton<IProducer<Null, string>>(sp =>
            {
                var config = new ProducerConfig
                {
                    BootstrapServers = configuration["Kafka:BootstrapServers"]!,
                    Acks = Acks.All,
                    EnableIdempotence = true,
                    MessageTimeoutMs = 5000
                }.WithSentinelSecurity();

                return new ProducerBuilder<Null, string>(config).BuildRecoverable();
            })
            .AddSingleton<INotificationPublisher, KafkaNotificationPublisher>()
            .AddSingleton<ITenantUsagePublisher, KafkaTenantUsagePublisher>()
            .AddSingleton<IReportingEventPublisher, KafkaReportingEventPublisher>()
            .AddSingleton<IDeadLetterPublisher, KafkaDeadLetterPublisher>()
            // audit-events, published after each reprocessed dead letter (ADR-0019).
            .AddSingleton<IAuditEventPublisher>(_ => new KafkaAuditEventPublisher(
                configuration["Kafka:BootstrapServers"]
                ?? throw new InvalidOperationException("Configuration 'Kafka:BootstrapServers' is required."),
                configuration["Kafka:AuditTopic"] ?? "audit-events"));

    private static IServiceCollection AddServices(this IServiceCollection services, IConfiguration configuration)
    {
        if (!Uri.TryCreate(configuration["Services:TenantsBillingBaseUrl"], UriKind.Absolute,
                out var tenantsBillingBaseUrl))
            throw new InvalidOperationException("Configuration 'Services:TenantsBillingBaseUrl' must be an absolute URL.");

        return services
            .AddHttpClient<TenantBillingGateway>((sp, client) =>
            {
                client.BaseAddress = tenantsBillingBaseUrl;
                client.Timeout = TimeSpan.FromSeconds(10);
            })
            .AddHttpMessageHandler<ServiceTokenHandler>()
            .Services
            .AddServiceTokens(configuration)
            .AddScoped<ITenantBillingGateway>(sp => sp.GetRequiredService<TenantBillingGateway>())
            .AddScoped<IChannelDeliveryService, ChannelDeliveryService>()
            .AddSingleton<IRetryPolicyEngine, RetryPolicyEngine>()
            .AddScoped<IFallbackExecutor, FallbackExecutor>()
            .AddSingleton<IChannelMetrics, ChannelMetrics>()
            .AddHostedService<NotificationConsumerHostedService>();
    }
}
