using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using System.Collections.Concurrent;
using TenantsBilling.Domain.Events;
using Sentinel.Metering;
using TenantsBilling.IntegrationTests.Metering;
using Sentinel.Auditing;
using Sentinel.Security.Testing;

namespace TenantsBilling.IntegrationTests.Support;

public sealed class TenantsBillingApiFactory : WebApplicationFactory<Program>
{
    public RecordingUsageSink UsageSink { get; } = new();

    /// <summary>Audit events the API published, in order.</summary>
    public RecordingAuditPublisher Audit { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:TenantsBillingDatabase", string.Empty);
        foreach (var (key, value) in TestIdentityProvider.Settings) builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            services.UseTestIdentityProvider();
            services.RemoveAll<IApiRequestUsageSink>();
            services.AddSingleton<IApiRequestUsageSink>(UsageSink);
            services.RemoveAll<IHostedService>();
            services.RemoveAll<ITenantEventPublisher>();
            services.AddSingleton<ITenantEventPublisher, NoOpTenantEventPublisher>();
            services.RemoveAll<IAuditEventPublisher>();
            services.AddSingleton<IAuditEventPublisher>(Audit);
        });
    }

    private sealed class NoOpTenantEventPublisher : ITenantEventPublisher
    {
        public Task PublishAsync(string eventType, object payload, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}

public sealed class RecordingAuditPublisher : IAuditEventPublisher
{
    public ConcurrentQueue<AuditEventEnvelope> Published { get; } = new();

    public Task PublishAsync(AuditEventEnvelope auditEvent, CancellationToken cancellationToken = default)
    {
        Published.Enqueue(auditEvent);
        return Task.CompletedTask;
    }
}
