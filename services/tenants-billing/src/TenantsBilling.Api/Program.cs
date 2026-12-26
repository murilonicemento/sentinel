using TenantsBilling.Api.Contracts;
using Scalar.AspNetCore;
using TenantsBilling.Api.Endpoints;
using TenantsBilling.Api.Security;
using TenantsBilling.Application.Services;
using TenantsBilling.Infrastructure;
using TenantsBilling.Infrastructure.Messaging.Outbox;
using Sentinel.Metering;
using Sentinel.Observability;
using Sentinel.Http;
using Sentinel.Auditing;
using TenantsBilling.Application.Auditing;
using Sentinel.Messaging;

var builder = WebApplication.CreateBuilder(args);
// Kafka credentials of this service (SASL/SCRAM), read once for every producer and consumer.
KafkaClientSecurity.Configure(builder.Configuration);
// Readiness fails while a Kafka producer is stuck after a fatal error (RecoverableProducer).
builder.Services.AddHealthChecks().AddKafkaProducers(ObservabilityExtensions.ReadinessTag);

builder.AddSentinelObservability("tenants-billing");
builder.Services.AddOpenApi(options => options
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
builder.Services.AddTenantsBillingAuthentication(builder.Configuration);

var postgresConnectionString = builder.Configuration.GetConnectionString("TenantsBillingDatabase");
var kafkaBootstrapServers = builder.Configuration["Kafka:BootstrapServers"]
    ?? throw new InvalidOperationException("Configuration 'Kafka:BootstrapServers' is required.");
var kafkaTopic = builder.Configuration["Kafka:Topic"] ?? "tenants-billing-events";
var auditTopic = builder.Configuration["Kafka:AuditTopic"] ?? "audit-events";

builder.Services.AddTenantsBillingInfrastructure(
    postgresConnectionString,
    kafkaBootstrapServers,
    kafkaTopic,
    usePostgres: !string.IsNullOrWhiteSpace(postgresConnectionString),
    auditTopic: auditTopic,
    outbox: new OutboxOptions
    {
        Interval = TimeSpan.FromSeconds(builder.Configuration.GetValue("Outbox:IntervalSeconds", 5)),
        BatchSize = builder.Configuration.GetValue("Outbox:BatchSize", 50),
        Retention = TimeSpan.FromDays(builder.Configuration.GetValue("Outbox:RetentionDays", 7))
    });

builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpCurrentActor(TenantAuditEvents.Source,
    (services, user) => services.GetRequiredService<TenantAccessEvaluator>().IsServicePrincipal(user));

builder.Services.AddScoped<TenantManagementService>();
builder.Services.AddScoped<PlanManagementService>();

if (!string.IsNullOrWhiteSpace(postgresConnectionString))
    builder.Services.AddHealthChecks().AddNpgSql(postgresConnectionString, name: "postgresql",
        tags: [ObservabilityExtensions.ReadinessTag], timeout: TimeSpan.FromSeconds(3));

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
app.UseExceptionHandler();
app.UseWhen(ApiProblems.IsVersionedApi, versioned => versioned.UseStatusCodePages());
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<ApiRequestMeteringMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference(options => options.WithTitle("Sentinel - Tenants & Billing API")).AllowAnonymous();
}

app.MapSentinelOperationalEndpoints();

app.MapTenantsBillingV1Endpoints();

app.Run();

public partial class Program;
