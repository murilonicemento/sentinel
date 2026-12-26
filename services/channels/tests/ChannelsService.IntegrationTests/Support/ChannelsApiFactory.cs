using System.Net.Http.Headers;
using ChannelsService.Application.DTOs;
using ChannelsService.Application.Interfaces;
using ChannelsService.Domain.Entities;
using ChannelsService.Domain.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Sentinel.Metering;
using ChannelsService.IntegrationTests.Metering;
using Sentinel.Auditing;
using Sentinel.Security.Testing;

namespace ChannelsService.IntegrationTests.Support;

public sealed class ChannelsApiFactory : WebApplicationFactory<Program>
{
    public RecordingUsageSink UsageSink { get; } = new();

    public FakeDispatchService Dispatch { get; } = new();
    public InMemoryDeliveryRepository Attempts { get; } = new();
    public RecordingNotificationPublisher Publisher { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in TestIdentityProvider.Settings) builder.UseSetting(key, value);
        builder.UseSetting("ServiceToken:TokenEndpoint", "https://idp.sentinel.test/realms/sentinel/protocol/openid-connect/token");
        builder.UseSetting("ServiceToken:ClientId", "channels");
        builder.UseSetting("ServiceToken:ClientSecret", "integration-tests-client-secret");

        builder.ConfigureTestServices(services =>
        {
            services.UseTestIdentityProvider();
            services.RemoveAll<IApiRequestUsageSink>();
            services.AddSingleton<IApiRequestUsageSink>(UsageSink);
            services.RemoveAll<IHostedService>();
            services.RemoveAll<INotificationDispatchService>();
            services.AddSingleton<INotificationDispatchService>(Dispatch);
            services.RemoveAll<IDeliveryRepository>();
            services.AddSingleton<IDeliveryRepository>(Attempts);
            services.RemoveAll<INotificationPublisher>();
            services.AddSingleton<INotificationPublisher>(Publisher);
            services.RemoveAll<IAuditEventPublisher>();
            services.AddSingleton<IAuditEventPublisher>(Audit);
        });
    }

    public RecordingAuditPublisher Audit { get; } = new();

    public HttpClient CreateClientWithToken(string? token)
    {
        var client = CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}

public sealed class FakeDispatchService : INotificationDispatchService
{
    private readonly List<string> _dispatched = [];

    public bool Succeeds { get; set; } = true;

    /// <summary>Event ids of every notification that reached the dispatch service.</summary>
    public IReadOnlyList<string> Dispatched
    {
        get { lock (_dispatched) return [.. _dispatched]; }
    }

    public Task<DeliveryResultDTO> DispatchAsync(NotificationEvent notification, CancellationToken cancellationToken)
    {
        lock (_dispatched) _dispatched.Add(notification.EventId);
        return Task.FromResult(new DeliveryResultDTO
        {
            Success = Succeeds,
            ProviderName = Succeeds ? "sms-provider" : null,
            Error = Succeeds ? null : "provider timeout at 10.0.0.12"
        });
    }
}

public sealed class InMemoryDeliveryRepository : IDeliveryRepository
{
    private readonly List<DeliveryAttempt> _attempts = [];
    private readonly Lock _lock = new();

    public Task AddAsync(DeliveryAttempt attempt)
    {
        lock (_lock) _attempts.Add(attempt);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DeliveryAttempt>> GetByEventAsync(string eventId)
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<DeliveryAttempt>>(_attempts.Where(a => a.EventId == eventId).ToList());
    }
}

public sealed class RecordingNotificationPublisher : INotificationPublisher
{
    private readonly List<NotificationEvent> _published = [];

    public IReadOnlyList<NotificationEvent> Published => _published;

    public Task PublishAsync(NotificationEvent notification, CancellationToken cancellationToken)
    {
        lock (_published) _published.Add(notification);
        return Task.CompletedTask;
    }
}

public sealed class RecordingAuditPublisher : IAuditEventPublisher
{
    public System.Collections.Concurrent.ConcurrentQueue<AuditEventEnvelope> Published { get; } = new();

    public Task PublishAsync(AuditEventEnvelope auditEvent, CancellationToken cancellationToken = default)
    {
        Published.Enqueue(auditEvent);
        return Task.CompletedTask;
    }
}
