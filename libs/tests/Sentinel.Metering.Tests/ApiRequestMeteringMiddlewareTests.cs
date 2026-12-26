using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Sentinel.Metering.Tests;

/// <summary>Which requests are counted and for which tenant (ADR-0016).</summary>
public class ApiRequestMeteringMiddlewareTests
{
    private static readonly Guid TenantA = Guid.NewGuid();
    private static readonly Guid TenantB = Guid.NewGuid();

    private readonly RecordingMeter _meter = new();

    private static DefaultHttpContext Request(string path, params Guid[] tenants)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            tenants.Select(t => new Claim("tenant_id", t.ToString())), authenticationType: "Bearer"));
        return context;
    }

    private async Task<IReadOnlyList<Guid>> RunAsync(DefaultHttpContext context, int status,
        Action<HttpContext>? endpoint = null)
    {
        var middleware = new ApiRequestMeteringMiddleware(ctx =>
        {
            endpoint?.Invoke(ctx);
            ctx.Response.StatusCode = status;
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(context, _meter);
        return _meter.Counted;
    }

    [Fact]
    public async Task ASuccessfulRequest_IsChargedToTheIdentitysOnlyTenant()
    {
        Assert.Equal([TenantA], await RunAsync(Request("/api/v1/anything", TenantA), 200));
    }

    [Fact]
    public async Task ARequestOfAMultiTenantIdentity_IsChargedToTheTenantItAuthorized()
    {
        Assert.Equal([TenantB], await RunAsync(Request("/api/v1/anything", TenantA, TenantB), 200,
            ctx => ApiRequestAttribution.Mark(ctx, TenantB)));
    }

    [Fact]
    public async Task ARequestThatAuthorizedTwoTenants_IsNotCharged()
    {
        Assert.Empty(await RunAsync(Request("/api/v1/anything", TenantA, TenantB), 200, ctx =>
        {
            ApiRequestAttribution.Mark(ctx, TenantA);
            ApiRequestAttribution.Mark(ctx, TenantB);
        }));
    }

    [Fact]
    public async Task AMultiTenantIdentity_WithoutATenantAuthorized_IsNotCharged()
    {
        Assert.Empty(await RunAsync(Request("/api/v1/anything", TenantA, TenantB), 200));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task AnUnsuccessfulRequest_IsNotCharged(int status)
    {
        Assert.Empty(await RunAsync(Request("/api/v1/anything", TenantA), status));
    }

    [Fact]
    public async Task ARequestOutsideV1_IsNotCharged()
    {
        Assert.Empty(await RunAsync(Request("/health/ready", TenantA), 200));
    }

    [Fact]
    public async Task ARequestOfAPlatformReader_IsNotCharged_EvenToItsOnlyTenant()
    {
        var context = Request("/api/v1/anything", TenantA);
        ((ClaimsIdentity)context.User.Identity!).AddClaim(new Claim("role", "Platform.Read"));

        Assert.Empty(await RunAsync(context, 200, ctx => ApiRequestAttribution.Mark(ctx, TenantB)));
    }

    [Fact]
    public async Task AnAnonymousRequest_IsNotCharged()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/anything";

        Assert.Empty(await RunAsync(context, 200));
    }

    private sealed class RecordingMeter : IApiRequestMeter
    {
        public List<Guid> Counted { get; } = [];

        public void Count(Guid tenantId) => Counted.Add(tenantId);
    }
}
