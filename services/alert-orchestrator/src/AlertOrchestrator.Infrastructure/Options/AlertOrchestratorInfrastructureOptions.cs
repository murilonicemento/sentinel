namespace AlertOrchestrator.Infrastructure.Options;

public sealed class AlertOrchestratorInfrastructureOptions
{
    public bool UsePostgreSql { get; set; } = false;
    public string PostgreSqlConnectionString { get; set; } = string.Empty;

    public bool UseRedis { get; set; } = false;
    public string RedisConnectionString { get; set; } = string.Empty;

    public string KafkaBootstrapServers { get; set; } = string.Empty;
    public string ConsumerGroupId { get; set; } = "alert-orchestrator-group";
    public string RiskUpdatedTopic { get; set; } = "risk-updated";
    public string RegionIntersectedTopic { get; set; } = "region-intersected";
    public string EventTopic { get; set; } = "alert-orchestrator-events";
    public string CommandTopic { get; set; } = "alert-commands";
    public string DeadLetterTopic { get; set; } = "alert-orchestrator-dead-letter";
    public string TenantUsageTopic { get; set; } = "tenant-usage-events";
    public string ReportingTopic { get; set; } = "reporting-events";
    public string AuditTopic { get; set; } = "audit-events";

    public TimeSpan IdempotencyExpiration { get; set; } = TimeSpan.FromHours(24);
    public TimeSpan? ExpirationCheckInterval { get; set; }
    public TimeSpan? EscalationCheckInterval { get; set; }

    /// <summary>How often the outbox relay sends pending messages (ADR-0014). Only used with PostgreSQL.</summary>
    public TimeSpan OutboxInterval { get; set; } = TimeSpan.FromSeconds(5);

    public int OutboxBatchSize { get; set; } = 50;

    /// <summary>How long sent outbox messages are kept before the relay deletes them.</summary>
    public TimeSpan OutboxRetention { get; set; } = TimeSpan.FromDays(7);

    public string? TenantsBillingBaseUrl { get; set; }
}