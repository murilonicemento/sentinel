using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using AlertOrchestrator.Infrastructure.Metering;
using Xunit;

namespace AlertOrchestrator.IntegrationTests.Metering;

/// <summary>Per-tenant counting and publication of API requests (ADR-0016).</summary>
public class ApiRequestMeterTests
{
    private static readonly Guid TenantA = Guid.Parse("6d3f1c8e-2b4a-4f1e-9c7d-1a2b3c4d5e6f");
    private static readonly Guid TenantB = Guid.Parse("7e4a2d9f-3c5b-4a2f-8d8e-2b3c4d5e6f70");

    private readonly RecordingSink _sink = new();

    private ApiRequestMeter Meter() => new(_sink, TimeSpan.FromMinutes(1), NullLogger<ApiRequestMeter>.Instance);

    [Fact]
    public async Task Flush_PublishesOneUsagePerTenantWithItsRequests()
    {
        var meter = Meter();
        meter.Count(TenantA);
        meter.Count(TenantA);
        meter.Count(TenantB);
        meter.Count(Guid.Empty);

        Assert.Equal(2, await meter.FlushAsync(CancellationToken.None));

        Assert.Equal(2, _sink.Published.Single(u => u.TenantId == TenantA).ApiRequests);
        Assert.Equal(1, _sink.Published.Single(u => u.TenantId == TenantB).ApiRequests);
        Assert.All(_sink.Published, u => Assert.Equal((0, 0, 0), (u.EventsConsumed, u.AlertsTriggered, u.ChannelUsage)));
        Assert.Equal(0, await meter.FlushAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AFailedFlush_IsSentAgainWithTheSameEventId_BeforeNewRequests()
    {
        var meter = Meter();
        meter.Count(TenantA);
        _sink.Fail = true;
        Assert.Equal(0, await meter.FlushAsync(CancellationToken.None));
        var failed = _sink.Attempted.Single();

        meter.Count(TenantA);
        _sink.Fail = false;
        await meter.FlushAsync(CancellationToken.None);
        await meter.FlushAsync(CancellationToken.None);

        Assert.Equal([failed.EventId], _sink.Published.Take(1).Select(u => u.EventId));
        Assert.Equal([1L, 1L], _sink.Published.Select(u => u.ApiRequests));
        Assert.NotEqual(_sink.Published[0].EventId, _sink.Published[1].EventId);
    }

    [Fact]
    public async Task Stop_PublishesWhatIsLeft()
    {
        var meter = Meter();
        meter.Count(TenantA);

        await meter.StopAsync(CancellationToken.None);

        Assert.Equal(1, _sink.Published.Single().ApiRequests);
    }

    [Fact]
    public void Usage_SerializesToTheTenantUsageContract()
    {
        var usage = new ApiRequestUsageEvent(TenantA, 0, 0, 42, 0, Guid.Parse("3e7f9a1b-5c2d-8e4f-9a6b-7c8d9e0f1a2b"));

        Assert.Equal(
            """{"TenantId":"6d3f1c8e-2b4a-4f1e-9c7d-1a2b3c4d5e6f","EventsConsumed":0,"AlertsTriggered":0,"ApiRequests":42,"ChannelUsage":0,"EventId":"3e7f9a1b-5c2d-8e4f-9a6b-7c8d9e0f1a2b"}""",
            JsonSerializer.Serialize(usage));
    }

    private sealed class RecordingSink : IApiRequestUsageSink
    {
        public bool Fail { get; set; }
        public List<ApiRequestUsageEvent> Attempted { get; } = [];
        public List<ApiRequestUsageEvent> Published { get; } = [];

        public Task PublishAsync(ApiRequestUsageEvent usage, CancellationToken cancellationToken)
        {
            Attempted.Add(usage);
            if (Fail) throw new InvalidOperationException("The broker is unavailable.");
            Published.Add(usage);
            return Task.CompletedTask;
        }
    }
}
