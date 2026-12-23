using System.Net;
using System.Text;
using Ingestion.Infrastructure.Write.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ingestion.UnitTests;

/// <summary>
/// Reads <c>GET /api/v1/tenants-billing/tenants/{id}/quota</c>. The sample is the one tenants-billing serializes in
/// <c>TenantQuotaContractTests</c>.
/// </summary>
public class TenantQuotaGatewayTests
{
    private const string Sample = """
        {"tenantId":"6f1c0f3e-2b7a-4f0e-9d43-1a2b3c4d5e6f","period":"2026-12","status":"HardLimit","events":{"used":100,"limit":100,"percentage":100,"status":"HardLimit"},"alerts":{"used":8,"limit":10,"percentage":80,"status":"SoftLimit"},"apiRequests":{"used":0,"limit":100,"percentage":0,"status":"WithinLimit"},"channels":{"used":0,"limit":5,"percentage":0,"status":"WithinLimit"}}
        """;

    private static string Envelope(string data) => $"{{\"statusCode\":200,\"success\":true,\"data\":{data.Trim()}}}";

    private readonly ManualClock _clock = new();

    private TenantBillingGateway Gateway(StubHandler handler) => new(
        new HttpClient(handler) { BaseAddress = new Uri("http://tenants-billing:8080") },
        NullLogger<TenantBillingGateway>.Instance, new TenantQuotaCache(_clock));

    [Fact]
    public async Task EventsAtTheHardLimit_ExhaustTheQuota()
    {
        var tenantId = Guid.NewGuid();
        var handler = new StubHandler(HttpStatusCode.OK, Envelope(Sample));

        Assert.True(await Gateway(handler).IsEventQuotaExhaustedAsync(tenantId));
        Assert.Equal($"/api/v1/tenants-billing/tenants/{tenantId}/quota", handler.RequestedPath);
    }

    [Fact]
    public async Task OtherResourcesAtTheHardLimit_DoNotExhaustTheEventQuota()
    {
        var data = Sample.Replace("\"events\":{\"used\":100,\"limit\":100,\"percentage\":100,\"status\":\"HardLimit\"}",
            "\"events\":{\"used\":10,\"limit\":100,\"percentage\":10,\"status\":\"WithinLimit\"}");

        Assert.False(await Gateway(new StubHandler(HttpStatusCode.OK, Envelope(data))).IsEventQuotaExhaustedAsync(
            Guid.NewGuid()));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task AnUnansweredQuota_DoesNotBlock(HttpStatusCode status)
    {
        Assert.False(await Gateway(new StubHandler(status, "{}")).IsEventQuotaExhaustedAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task AnUnreachableService_DoesNotBlock()
    {
        Assert.False(await Gateway(new StubHandler(failure: new HttpRequestException("refused")))
            .IsEventQuotaExhaustedAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task TheAnswer_IsReusedUntilItExpires()
    {
        var tenantId = Guid.NewGuid();
        var handler = new StubHandler(HttpStatusCode.OK, Envelope(Sample));
        var gateway = Gateway(handler);

        await gateway.IsEventQuotaExhaustedAsync(tenantId);
        await gateway.IsEventQuotaExhaustedAsync(tenantId);
        Assert.Equal(1, handler.Calls);

        _clock.Advance(TenantQuotaCache.Lifetime + TimeSpan.FromSeconds(1));
        await gateway.IsEventQuotaExhaustedAsync(tenantId);
        Assert.Equal(2, handler.Calls);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class StubHandler(HttpStatusCode status = HttpStatusCode.OK, string body = "{}",
        Exception? failure = null) : HttpMessageHandler
    {
        public string? RequestedPath { get; private set; }
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            RequestedPath = request.RequestUri?.AbsolutePath;
            if (failure is not null) throw failure;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
