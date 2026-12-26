using Confluent.Kafka;
using Microsoft.Extensions.Configuration;

namespace Sentinel.Messaging;

/// <summary>
/// The Kafka credentials of this process. Each service is one Kafka principal (SASL/SCRAM user, whose ACLs list the
/// topics and consumer groups it may use), so the credentials are read once at startup from the
/// <c>KafkaSecurity</c> section and applied to every producer, consumer and admin client with
/// <see cref="WithSentinelSecurity{TConfig}"/>. With <c>KafkaSecurity:CaLocation</c> (the PEM file of the CA that signed
/// the broker certificate) the connection uses TLS and checks the broker's certificate and host name (ADR-0021). Without
/// <c>KafkaSecurity:Username</c> the clients connect without authentication, and without <c>CaLocation</c> without TLS,
/// as local runs and Testcontainers brokers do.
/// </summary>
public static class KafkaClientSecurity
{
    public const string SectionName = "KafkaSecurity";

    private static volatile Settings? _settings;

    /// <summary>
    /// Reads the <c>KafkaSecurity</c> section. Call it at startup, before any Kafka client is built; it fails when a
    /// username is set without a password or with an unknown mechanism, naming the key and never the value.
    /// </summary>
    public static void Configure(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var caLocation = section["CaLocation"];
        if (string.IsNullOrWhiteSpace(caLocation)) caLocation = null;
        else if (!File.Exists(caLocation))
            throw new InvalidOperationException($"{SectionName}:CaLocation names a file that does not exist.");

        var username = section["Username"];
        if (string.IsNullOrWhiteSpace(username))
        {
            _settings = caLocation is null ? null : new Settings(null, null, SaslMechanism.ScramSha512, caLocation);
            return;
        }

        var secret = section["Password"];
        if (string.IsNullOrEmpty(secret))
            throw new InvalidOperationException(
                $"{SectionName}:Password is required when {SectionName}:Username is set.");

        var mechanismName = section["Mechanism"];
        var mechanism = SaslMechanism.ScramSha512;
        if (!string.IsNullOrWhiteSpace(mechanismName) && !Enum.TryParse(mechanismName, ignoreCase: true, out mechanism))
            throw new InvalidOperationException(
                $"{SectionName}:Mechanism must be one of {string.Join(", ", Enum.GetNames<SaslMechanism>())}.");

        _settings = new Settings(username, secret, mechanism, caLocation);
    }

    /// <summary>The Kafka principal of this process, or <c>null</c> when it connects without authentication.</summary>
    public static string? Username => _settings?.Username;

    /// <summary>Adds this process's credentials to a client configuration; a no-op without credentials.</summary>
    public static TConfig WithSentinelSecurity<TConfig>(this TConfig config) where TConfig : ClientConfig
    {
        if (_settings is not { } settings) return config;

        var tls = settings.CaLocation is not null;
        if (tls)
        {
            config.SslCaLocation = settings.CaLocation;
            config.EnableSslCertificateVerification = true;
            config.SslEndpointIdentificationAlgorithm = SslEndpointIdentificationAlgorithm.Https;
        }

        if (settings.Username is null)
        {
            config.SecurityProtocol = SecurityProtocol.Ssl;
            return config;
        }

        config.SecurityProtocol = tls ? SecurityProtocol.SaslSsl : SecurityProtocol.SaslPlaintext;
        config.SaslMechanism = settings.Mechanism;
        config.SaslUsername = settings.Username;
        config.SaslPassword = settings.Secret;
        return config;
    }

    /// <summary>Forgets the credentials. For tests only.</summary>
    public static void Reset() => _settings = null;

    private sealed record Settings(string? Username, string? Secret, SaslMechanism Mechanism, string? CaLocation)
    {
        // Keeps the secret out of logs and exception messages if the record is ever printed.
        public override string ToString() => $"{Username} ({Mechanism})";
    }
}
