using Elastic.Clients.Elasticsearch;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using StackExchange.Redis;
using HealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace Reporting.Infrastructure.HealthChecks;

public static class ReportingHealthChecks
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// PostgreSQL, the source of truth of every write and read, makes the service unready. Elasticsearch and Redis are
    /// derived stores (ADR-0013): without them the service still answers, so they only degrade it.
    /// </summary>
    public static IHealthChecksBuilder AddReportingReadinessChecks(this IHealthChecksBuilder builder, string tag) =>
        builder
            .AddCheck<PostgreSqlHealthCheck>("postgresql", HealthStatus.Unhealthy, [tag], Timeout)
            .AddCheck<ElasticsearchHealthCheck>("elasticsearch", HealthStatus.Degraded, [tag], Timeout)
            .AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded, [tag], Timeout);

    internal sealed class PostgreSqlHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await using var command = dataSource.CreateCommand("SELECT 1");
                await command.ExecuteScalarAsync(cancellationToken);
                return HealthCheckResult.Healthy();
            }
            catch (NpgsqlException exception)
            {
                return new HealthCheckResult(context.Registration.FailureStatus, "PostgreSQL did not answer.", exception);
            }
        }
    }

    internal sealed class ElasticsearchHealthCheck(ElasticsearchClient client) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            var response = await client.PingAsync(cancellationToken);
            return response.IsValidResponse
                ? HealthCheckResult.Healthy()
                : new HealthCheckResult(context.Registration.FailureStatus, "Elasticsearch did not answer the ping.");
        }
    }

    internal sealed class RedisHealthCheck(IDatabase database) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await database.PingAsync().WaitAsync(cancellationToken);
                return HealthCheckResult.Healthy();
            }
            catch (Exception exception) when (exception is RedisException or TimeoutException)
            {
                return new HealthCheckResult(context.Registration.FailureStatus, "Redis did not answer the ping.",
                    exception: exception);
            }
        }
    }
}
