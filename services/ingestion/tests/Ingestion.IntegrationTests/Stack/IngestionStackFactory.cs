using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Ingestion.Api;
using Ingestion.Application.Interfaces.Services;
using Ingestion.IntegrationTests.V1;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MongoDB.Bson;
using MongoDB.Driver;
using Npgsql;
using Testcontainers.Kafka;
using Testcontainers.Minio;
using Testcontainers.MongoDb;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;
using Xunit;
using Sentinel.Metering;
using Ingestion.IntegrationTests.Metering;
using Sentinel.Security.Testing;

namespace Ingestion.IntegrationTests.Stack;

/// <summary>
/// The whole ingestion write path on real stores: Postgres with the ingestion section of
/// <c>platform/init-db/postgres/2-schema.sql</c>, MongoDB with the unique <c>EventId</c> indexes of
/// <c>2-schema.js</c>, Redis, MinIO and Kafka. Only the calls to other services (tenants-billing, geospatial) are
/// replaced, because they are outside this service.
/// </summary>
public sealed class IngestionStackFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public RecordingUsageSink UsageSink { get; } = new();

    public static readonly Guid TenantA = Guid.Parse("6d3f1c8e-1a52-4b0e-9a59-2f0d6f1b9a01");
    public static readonly Guid TenantB = Guid.Parse("6d3f1c8e-1a52-4b0e-9a59-2f0d6f1b9a02");

    /// <summary>Tenant A's earthquake data source, subscribed to the (stubbed) USGS source.</summary>
    public static readonly Guid EarthquakeDataSource = Guid.Parse("6d3f1c8e-1a52-4b0e-9a59-2f0d6f1b9e01");

    /// <summary>Two earthquakes the stubbed USGS reports around São Paulo, one hour ago.</summary>
    public static readonly string[] PolledEarthquakes = ["us7000test1", "us7000test2"];

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:15.5")
        .WithDatabase("ingestion").Build();

    // No credentials: the mongo image then skips the temporary init server, whose port was sometimes still bound
    // when the real mongod started under the load of the whole solution run (exit 48, "Address already in use").
    private readonly MongoDbContainer _mongo = new MongoDbBuilder("mongo:7").WithUsername(string.Empty).WithPassword(string.Empty)
        .Build();
    private readonly RedisContainer _redis = new RedisBuilder("redis:7").Build();
    private readonly KafkaContainer _kafka = new KafkaBuilder("confluentinc/cp-kafka:7.6.0").Build();

    // Same image as platform/docker-compose.yml (the public MinIO images are no longer published).
    private readonly MinioContainer _minio = new MinioBuilder(
        "cgr.dev/chainguard/minio@sha256:e70b2b1e74d79457f808710483bd726ff364529ca30736eaa15a6ab547d3a5a7").Build();

    public string PostgresConnectionString => _postgres.GetConnectionString();
    public string KafkaBootstrapServers => _kafka.GetBootstrapAddress();
    public IMongoDatabase ReadDatabase => new MongoClient(_mongo.GetConnectionString()).GetDatabase("IngestionReadDatabase");

    async Task IAsyncLifetime.InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _mongo.StartAsync(), _redis.StartAsync(), _kafka.StartAsync(),
            _minio.StartAsync());
        await ApplyIngestionSchemaAsync();
        await CreateReadModelIndexesAsync();
        await CreateTopicsAsync();
    }

    /// <summary>
    /// The topics the outbox relay publishes to, created up front as kafka-init does: a test that subscribes before
    /// the first publication would otherwise get "Unknown topic or partition".
    /// </summary>
    private async Task CreateTopicsAsync()
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = KafkaBootstrapServers })
            .Build();
        await admin.CreateTopicsAsync(new[] { "climatic-event-detected", "disaster-event-detected", "tenant-usage-events" }
            .Select(topic => new TopicSpecification { Name = topic, NumPartitions = 1, ReplicationFactor = 1 }));
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await Task.WhenAll(_postgres.DisposeAsync().AsTask(), _mongo.DisposeAsync().AsTask(),
            _redis.DisposeAsync().AsTask(), _kafka.DisposeAsync().AsTask(), _minio.DisposeAsync().AsTask());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:IngestionWriteDatabase", PostgresConnectionString);
        builder.UseSetting("ConnectionStrings:IngestionReadDatabase", _mongo.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Redis", _redis.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Kafka", KafkaBootstrapServers);
        builder.UseSetting("MinIO:Host", _minio.Hostname);
        builder.UseSetting("MinIO:Port", _minio.GetMappedPublicPort(9000).ToString());
        builder.UseSetting("MinIO:AccessKey", _minio.GetAccessKey());
        builder.UseSetting("MinIO:SecretKey", _minio.GetSecretKey());
        builder.UseSetting("MinIO:BucketName", "ingestion-tests");
        builder.UseSetting("Outbox:IntervalSeconds", "1");
        builder.UseSetting("Polling:Earthquake:Enabled", "true");
        builder.UseSetting("Polling:Earthquake:BaseUrl", "https://usgs.test");
        builder.UseSetting("Polling:Earthquake:Subscriptions:0:TenantId", TenantA.ToString());
        builder.UseSetting("Polling:Earthquake:Subscriptions:0:DataSourceId", EarthquakeDataSource.ToString());
        builder.UseSetting("Polling:Earthquake:Subscriptions:0:Latitude", "-23.55");
        builder.UseSetting("Polling:Earthquake:Subscriptions:0:Longitude", "-46.63");
        builder.UseSetting("Polling:Earthquake:Subscriptions:0:RadiusKm", "200");
        foreach (var (key, value) in TestIdentityProvider.Settings) builder.UseSetting(key, value);
        builder.UseSetting("ServiceToken:TokenEndpoint", "https://idp.sentinel.test/realms/sentinel/protocol/openid-connect/token");
        builder.UseSetting("ServiceToken:ClientId", "ingestion");
        builder.UseSetting("ServiceToken:ClientSecret", "integration-tests-client-secret");

        builder.ConfigureTestServices(services =>
        {
            services.UseTestIdentityProvider();
            services.RemoveAll<IApiRequestUsageSink>();
            services.AddSingleton<IApiRequestUsageSink>(UsageSink);
            services.RemoveAll<ITenantBillingGateway>();
            services.AddSingleton<ITenantBillingGateway>(new ActiveTenants(this));
            services.RemoveAll<IGeospatialValidationService>();
            services.AddSingleton<IGeospatialValidationService, ValidCoordinates>();
            services.AddHttpClient("Earthquake").ConfigurePrimaryHttpMessageHandler(() => new UsgsStub());
        });
    }

    public HttpClient ClientFor(string role, params Guid[] tenants)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokens.User([role], tenants));
        return client;
    }

    public async Task<T?> ScalarAsync<T>(string sql, object? parameter = null)
    {
        await using var connection = new NpgsqlConnection(PostgresConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        if (parameter is not null) command.Parameters.AddWithValue("p", parameter);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    /// <summary>Runs the ingestion section of the real bootstrap script, so a broken script fails here first.</summary>
    private async Task ApplyIngestionSchemaAsync()
    {
        var script = await File.ReadAllLinesAsync(Path.Combine(RepositoryRoot(), "platform", "init-db", "postgres",
            "2-schema.sql"));
        var section = script
            .SkipWhile(line => !line.StartsWith(@"\c ingestion"))
            .Skip(1)
            .TakeWhile(line => !line.StartsWith(@"\c "));

        await using var connection = new NpgsqlConnection(PostgresConnectionString);
        await connection.OpenAsync();
        await using (var schema = new NpgsqlCommand(string.Join('\n', section), connection))
            await schema.ExecuteNonQueryAsync();
        await using var tenants = new NpgsqlCommand(
            "INSERT INTO tenant (id, name) VALUES (@a, 'Tenant A'), (@b, 'Tenant B')", connection);
        tenants.Parameters.AddWithValue("a", TenantA);
        tenants.Parameters.AddWithValue("b", TenantB);
        await tenants.ExecuteNonQueryAsync();

        await using var earthquakeSource = new NpgsqlCommand("""
            INSERT INTO data_source (id, name, endpoint, data_source_type, measurement_type, collection_frequency, tenant_id)
            VALUES (@id, 'usgs', 'https://earthquake.usgs.gov', 'Api', 'Earthquake', 'Hourly', @tenant);
            INSERT INTO event_type_permission (id, data_source_id, event_domain, event_type)
            VALUES (gen_random_uuid(), @id, 'Disaster', 'Earthquake');
            """, connection);
        earthquakeSource.Parameters.AddWithValue("id", EarthquakeDataSource);
        earthquakeSource.Parameters.AddWithValue("tenant", TenantA);
        await earthquakeSource.ExecuteNonQueryAsync();
    }

    private async Task CreateReadModelIndexesAsync()
    {
        foreach (var name in new[] { "climaticEvents", "disasterEvents" })
            await ReadDatabase.GetCollection<BsonDocument>(name).Indexes.CreateOneAsync(
                new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("EventId"),
                    new CreateIndexOptions { Unique = true }));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Sentinel.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Sentinel.sln not found.");
    }

    /// <summary>USGS FDSN GeoJSON for <see cref="PolledEarthquakes"/>.</summary>
    private sealed class UsgsStub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var time = DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeMilliseconds();
            var features = PolledEarthquakes.Select((id, index) =>
                $$$"""{"id":"{{{id}}}","properties":{"mag":{{{(4.5 + index).ToString(System.Globalization.CultureInfo.InvariantCulture)}}},"magType":"mww","time":{{{time + index}}}},"geometry":{"type":"Point","coordinates":[-46.6,-23.5,10.0]}}""");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""{"type":"FeatureCollection","features":[{{string.Join(',', features)}}]}""",
                    System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    /// <summary>Active tenants (id and name) that only the tenants-billing stand-in knows.</summary>
    public ConcurrentDictionary<Guid, string> BillingTenants { get; } = new();

    /// <summary>Tenants whose event quota the tenants-billing stand-in reports as exhausted.</summary>
    public ConcurrentDictionary<Guid, bool> ExhaustedEventQuotas { get; } = new();

    private sealed class ActiveTenants(IngestionStackFactory stack) : ITenantBillingGateway
    {
        public Task<bool> ValidateTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<TenantLookup> FindTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(stack.BillingTenants.TryGetValue(tenantId, out var name)
                ? new TenantLookup(TenantLookupStatus.Found, name, IsActive: true)
                : TenantLookup.NotFound);

        public Task<bool> IsEventQuotaExhaustedAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(stack.ExhaustedEventQuotas.ContainsKey(tenantId));
    }

    private sealed class ValidCoordinates : IGeospatialValidationService
    {
        public Task<bool> ValidateCoordinatesAsync(double latitude, double longitude,
            CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
