using System.Text.RegularExpressions;
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using Sentinel.Messaging.Reliability;
using Xunit;

namespace Sentinel.Messaging.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class KafkaClientSecurityCollection
{
    // The credentials are process-wide: tests that set them must not run next to tests that build clients.
    public const string Name = "kafka-client-security";
}

[Collection(KafkaClientSecurityCollection.Name)]
public sealed class KafkaClientSecurityTests : IDisposable
{
    public void Dispose() => KafkaClientSecurity.Reset();

    private static void Configure(Dictionary<string, string?> values) =>
        KafkaClientSecurity.Configure(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Fact]
    public void WithoutAUsername_ClientsConnectWithoutAuthentication()
    {
        Configure(new() { ["KafkaSecurity:Password"] = "ignored-without-user" }); // sentinel:allow-secret

        var config = new ProducerConfig { BootstrapServers = "kafka:9092" }.WithSentinelSecurity();

        Assert.Null(config.SecurityProtocol);
        Assert.Null(config.SaslUsername);
        Assert.Null(KafkaClientSecurity.Username);
    }

    [Fact]
    public void WithCredentials_EveryClientUsesScramOverSasl()
    {
        Configure(new() { ["KafkaSecurity:Username"] = "geospatial", ["KafkaSecurity:Password"] = "unit-test-only" }); // sentinel:allow-secret

        var producer = new ProducerConfig { BootstrapServers = "kafka:9092" }.WithSentinelSecurity();
        var consumer = ReliableConsumerLoop.CreateConfig("kafka:9092", "geospatial-service-consumer");

        foreach (var config in new ClientConfig[] { producer, consumer })
        {
            Assert.Equal(SecurityProtocol.SaslPlaintext, config.SecurityProtocol);
            Assert.Equal(SaslMechanism.ScramSha512, config.SaslMechanism);
            Assert.Equal("geospatial", config.SaslUsername);
            Assert.Equal("unit-test-only", config.SaslPassword);
        }
        Assert.Equal("geospatial", KafkaClientSecurity.Username);
    }

    [Fact]
    public void WithACaFile_ClientsUseTlsAndCheckTheBrokerCertificate()
    {
        var ca = Path.GetTempFileName();
        try
        {
            Configure(new()
            {
                ["KafkaSecurity:Username"] = "geospatial",
                ["KafkaSecurity:Password"] = "unit-test-only", // sentinel:allow-secret
                ["KafkaSecurity:CaLocation"] = ca
            });

            var producer = new ProducerConfig { BootstrapServers = "kafka:9092" }.WithSentinelSecurity();
            var consumer = ReliableConsumerLoop.CreateConfig("kafka:9092", "geospatial-service-consumer");
            var admin = new AdminClientConfig { BootstrapServers = "kafka:9092" }.WithSentinelSecurity();

            foreach (var config in new ClientConfig[] { producer, consumer, admin })
            {
                Assert.Equal(SecurityProtocol.SaslSsl, config.SecurityProtocol);
                Assert.Equal(ca, config.SslCaLocation);
                Assert.True(config.EnableSslCertificateVerification);
                Assert.Equal(SslEndpointIdentificationAlgorithm.Https, config.SslEndpointIdentificationAlgorithm);
                Assert.Equal("geospatial", config.SaslUsername);
            }
        }
        finally
        {
            File.Delete(ca);
        }
    }

    [Fact]
    public void WithACaFileAndNoUsername_ClientsUseTlsWithoutAuthentication()
    {
        var ca = Path.GetTempFileName();
        try
        {
            Configure(new() { ["KafkaSecurity:CaLocation"] = ca });

            var config = new ProducerConfig { BootstrapServers = "kafka:9092" }.WithSentinelSecurity();

            Assert.Equal(SecurityProtocol.Ssl, config.SecurityProtocol);
            Assert.Equal(ca, config.SslCaLocation);
            Assert.Null(config.SaslUsername);
        }
        finally
        {
            File.Delete(ca);
        }
    }

    [Fact]
    public void AMissingCaFile_FailsAtStartupNamingTheKey()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Configure(new()
        {
            ["KafkaSecurity:Username"] = "geospatial",
            ["KafkaSecurity:Password"] = "unit-test-only", // sentinel:allow-secret
            ["KafkaSecurity:CaLocation"] = "/nonexistent/ca.crt"
        }));

        Assert.Contains("KafkaSecurity:CaLocation", error.Message);
        Assert.DoesNotContain("unit-test-only", error.Message);
    }

    [Fact]
    public void MechanismCanBeChosen()
    {
        Configure(new()
        {
            ["KafkaSecurity:Username"] = "geospatial",
            ["KafkaSecurity:Password"] = "unit-test-only", // sentinel:allow-secret
            ["KafkaSecurity:Mechanism"] = "scramsha256"
        });

        Assert.Equal(SaslMechanism.ScramSha256, new ConsumerConfig().WithSentinelSecurity().SaslMechanism);
    }

    [Fact]
    public void AUsernameWithoutPassword_FailsNamingTheKey()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Configure(new() { ["KafkaSecurity:Username"] = "geospatial" }));

        Assert.Contains("KafkaSecurity:Password", exception.Message);
    }

    [Fact]
    public void AnUnknownMechanism_FailsWithoutShowingTheSecret()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Configure(new()
        {
            ["KafkaSecurity:Username"] = "geospatial",
            ["KafkaSecurity:Password"] = "unit-test-only", // sentinel:allow-secret
            ["KafkaSecurity:Mechanism"] = "Kerberos"
        }));

        Assert.Contains("KafkaSecurity:Mechanism", exception.Message);
        Assert.DoesNotContain("unit-test-only", exception.Message);
    }
}

/// <summary>
/// Every Kafka client in the services, libs and tools applies the process's credentials: a client built without
/// them is refused by the broker, and only on the path that uses it.
/// </summary>
public sealed class KafkaClientSecurityConventionTests
{
    private static readonly Regex ClientConfig = new(@"new (Producer|Consumer|AdminClient|Client)Config\b");

    [Fact]
    public void EveryKafkaClientConfig_AppliesWithSentinelSecurity()
    {
        var root = RepositoryRoot();
        var missing = new List<string>();
        foreach (var directory in new[] { "services", "libs/src", "tools/src" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/tests/") || relative.Contains("/bin/") || relative.Contains("/obj/")) continue;

                var text = File.ReadAllText(file);
                var configs = ClientConfig.Matches(text).Count;
                var secured = Regex.Matches(text, @"\.WithSentinelSecurity\(\)").Count;
                if (configs > secured) missing.Add($"{relative}: {configs} configs, {secured} secured");
            }

        Assert.True(missing.Count == 0, "Kafka clients without WithSentinelSecurity():\n" + string.Join("\n", missing));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Sentinel.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Sentinel.sln not found above the tests.");
    }
}
