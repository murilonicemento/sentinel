using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using StackExchange.Redis;

namespace RiskEvaluation.IntegrationTests.Persistence;

/// <summary>
/// Redis started by the platform's own <c>platform/init-db/redis/start.sh</c>, with one ACL user per service, and a
/// connection as <c>risk-evaluation</c>: a key outside the service's prefixes, or a command the ACL denies (SCAN, KEYS), fails
/// here as it would in compose. The passwords are random per run.
/// </summary>
public sealed class PlatformRedis : IAsyncDisposable
{
    public const string User = "risk-evaluation";

    private static readonly string[] Users =
        ["INGESTION", "RISK_CATALOG", "RISK_EVALUATION", "ALERT_ORCHESTRATOR", "CHANNELS", "REPORTING"];

    private readonly Dictionary<string, string> _secrets =
        Users.Append("").ToDictionary(user => user.Length == 0 ? "REDIS_PASSWORD" : $"REDIS_{user}_PASSWORD",
            _ => Guid.NewGuid().ToString("N"));

    private readonly IContainer _container;

    public PlatformRedis()
    {
        _container = new ContainerBuilder("redis:7")
            .WithEntrypoint("/bin/sh", "/init/start.sh")
            .WithBindMount(Path.Combine(RepositoryRoot(), "platform", "init-db", "redis"), "/init", AccessMode.ReadOnly)
            .WithEnvironment(_secrets)
            .WithPortBinding(6379, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
            .Build();
    }

    public Task StartAsync() => _container.StartAsync();

    /// <summary>The connection string of the service's ACL user.</summary>
    public string ConnectionString => Options(User, $"REDIS_{User.Replace('-', '_').ToUpperInvariant()}_PASSWORD");

    /// <summary>The connection string of the operators' default user, to inspect what the service wrote.</summary>
    public string AdminConnectionString => Options("default", "REDIS_PASSWORD");

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private string Options(string user, string secretVariable)
    {
        var options = new ConfigurationOptions { User = user, Password = _secrets[secretVariable] };
        options.EndPoints.Add(_container.Hostname, _container.GetMappedPublicPort(6379));
        return options.ToString(includePassword: true);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Sentinel.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Sentinel.sln not found above the tests.");
    }
}
