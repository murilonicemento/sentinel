using Microsoft.AspNetCore.Mvc;
using Reporting.Api.Contracts;
using Reporting.Api.Security;
using Reporting.Application;
using Reporting.Application.Services;
using Reporting.Infrastructure;
using Reporting.Infrastructure.HealthChecks;
using Scalar.AspNetCore;
using Sentinel.Auditing;
using Sentinel.Metering;
using Sentinel.Observability;
using Sentinel.Http;
using Sentinel.Messaging;

var builder = WebApplication.CreateBuilder(args);
// Kafka credentials of this service (SASL/SCRAM), read once for every producer and consumer.
KafkaClientSecurity.Configure(builder.Configuration);
// Readiness fails while a Kafka producer is stuck after a fatal error (RecoverableProducer).
builder.Services.AddHealthChecks().AddKafkaProducers(ObservabilityExtensions.ReadinessTag);

builder.AddSentinelObservability("reporting", activitySources: ["ReportingService"], meters: ["ReportingService"]);

builder.Services.AddControllers();
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    var defaultFactory = options.InvalidModelStateResponseFactory;
    options.InvalidModelStateResponseFactory = context =>
        ApiProblems.IsVersionedApi(context.HttpContext) ? ModelValidationProblems.For(context) : defaultFactory(context);
});
builder.Services.AddOpenApi(options => options.MarkDeprecatedOperations()
    .AddSentinelExamples(ApiProblems.ServiceName, ApiProblems.DefaultCodeFor));
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        var status = context.ProblemDetails.Status ?? StatusCodes.Status500InternalServerError;
        ApiProblems.Enrich(context.ProblemDetails, context.HttpContext, ApiProblems.DefaultCodeFor(status));
    };
});
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddReportingAuthentication(builder.Configuration);

// The actor of audited actions is the validated token's subject (ADR-0019).
builder.Services.AddHttpCurrentActor(ReportingReplayService.AuditSource,
    (services, user) => services.GetRequiredService<TenantAccessEvaluator>().IsServicePrincipal(user));
builder.Services.AddHealthChecks().AddReportingReadinessChecks(ObservabilityExtensions.ReadinessTag);
builder.Services.AddApplicationServices();
builder.Services.AddInfrastructureServices(builder.Configuration);

// API requests counted per tenant for the plan's ApiRequests quota (ADR-0016).
builder.Services.AddHttpContextAccessor();
builder.Services.AddApiRequestMetering(
    builder.Configuration["Kafka:BootstrapServers"]
        ?? throw new InvalidOperationException("Configuration 'Kafka:BootstrapServers' is required."),
    builder.Configuration["ApiRequestMetering:Topic"]
        ?? throw new InvalidOperationException("Configuration 'ApiRequestMetering:Topic' is required."),
    TimeSpan.FromSeconds(builder.Configuration.GetValue("ApiRequestMetering:FlushIntervalSeconds", 60)));

var app = builder.Build();

app.UseSentinelRequestLogging();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference(options => options.WithTitle("Sentinel - Reporting API")).AllowAnonymous();
}

app.UseExceptionHandler();
app.UseWhen(ApiProblems.IsVersionedApi, versioned => versioned.UseStatusCodePages());
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<ApiRequestMeteringMiddleware>();
app.MapControllers();
app.MapSentinelOperationalEndpoints();

app.Run();

namespace Reporting.Api
{
    public partial class Program
    {
    }
}
