using ApiGateway.Api.RateLimiting;
using Ocelot.DependencyInjection;
using Ocelot.Middleware;
using Sentinel.Observability;
using Sentinel.Security.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.AddSentinelObservability("api-gateway");
builder.Services.AddOpenApi();
builder.Services.AddGatewayRateLimiting(builder.Configuration);
// Only valid identity-provider tokens are routed (ADR-0020); roles and tenants are still checked by each service.
builder.Services.AddSentinelAuthentication(builder.Configuration);
builder.Configuration.AddJsonFile("ocelot.json", optional: false, reloadOnChange: true);
builder.Services.AddOcelot();

var app = builder.Build();

app.UseSentinelRequestLogging();
app.UseHttpsRedirection();
app.UseRateLimiter();

// Ocelot answers every request that reaches it, so the gateway's own endpoints (health, /metrics, OpenAPI) run first;
// the endpoint middleware passes unmatched requests on to Ocelot. The rate limit runs before authentication, so a flood
// of invalid tokens is limited too. A request with no endpoint (everything Ocelot routes) gets the fallback policy:
// without a valid token it is answered 401 here and never reaches a service.
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapSentinelOperationalEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.UseEndpoints(_ => { });

await app.UseOcelot();

app.Run();

public partial class Program;
