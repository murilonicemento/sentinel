using System.Net;
using System.Text;
using Ingestion.Application.Interfaces.Services;
using Ingestion.Infrastructure.Write.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ingestion.UnitTests;

public class TenantBillingGatewayRouteTests
{
    [Fact]
    public async Task ValidateTenantAsync_CallsVersionedRouteAndAcceptsEnvelope()
    {
        var tenantId = Guid.NewGuid();
        var handler = new RecordingHandler(
            "{\"statusCode\":200,\"success\":true,\"data\":{\"status\":\"Active\"}}");
        var gateway = new TenantBillingGateway(
            new HttpClient(handler) { BaseAddress = new Uri("http://tenants-billing:8080") },
            NullLogger<TenantBillingGateway>.Instance, new TenantQuotaCache(TimeProvider.System));

        var isActive = await gateway.ValidateTenantAsync(tenantId, CancellationToken.None);

        Assert.True(isActive);
        Assert.Equal($"/api/v1/tenants-billing/tenants/{tenantId}", handler.RequestedPath);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{\"data\":{\"name\":\"Defesa Civil SP\",\"status\":\"Active\"}}", TenantLookupStatus.Found, true)]
    [InlineData(HttpStatusCode.OK, "{\"data\":{\"name\":\"Defesa Civil SP\",\"status\":\"Suspended\"}}", TenantLookupStatus.Found, false)]
    [InlineData(HttpStatusCode.OK, "{\"data\":{\"status\":\"Active\"}}", TenantLookupStatus.Unavailable, false)]
    [InlineData(HttpStatusCode.NotFound, "{}", TenantLookupStatus.NotFound, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}", TenantLookupStatus.Unavailable, false)]
    public async Task FindTenantAsync_MapsTheTenantsBillingAnswer(HttpStatusCode status, string body,
        TenantLookupStatus expected, bool expectedActive)
    {
        var tenantId = Guid.NewGuid();
        var handler = new RecordingHandler(body, status);
        var gateway = new TenantBillingGateway(
            new HttpClient(handler) { BaseAddress = new Uri("http://tenants-billing:8080") },
            NullLogger<TenantBillingGateway>.Instance, new TenantQuotaCache(TimeProvider.System));

        var lookup = await gateway.FindTenantAsync(tenantId, CancellationToken.None);

        Assert.Equal(expected, lookup.Status);
        Assert.Equal(expectedActive, lookup.IsActive);
        Assert.Equal(expected == TenantLookupStatus.Found ? "Defesa Civil SP" : null, lookup.Name);
        Assert.Equal($"/api/v1/tenants-billing/tenants/{tenantId}", handler.RequestedPath);
    }

    private sealed class RecordingHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? RequestedPath { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestedPath = request.RequestUri?.AbsolutePath;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
