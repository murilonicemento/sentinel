using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using AuditCompliance.Api.Errors;
using AuditCompliance.Api.Filters;
using AuditCompliance.Api.Security;
using AuditCompliance.Application;
using AuditCompliance.Infrastructure;
using AuditCompliance.Infrastructure.Observability;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Models;
using Scalar.AspNetCore;
using Sentinel.Metering;
using Sentinel.Observability;
using Sentinel.Security.AspNetCore;
using Sentinel.Http;
using Sentinel.Messaging;

var builder = WebApplication.CreateBuilder(args);
// Kafka credentials of this service (SASL/SCRAM), read once for every producer and consumer.
KafkaClientSecurity.Configure(builder.Configuration);
// Readiness fails while a Kafka producer is stuck after a fatal error (RecoverableProducer).
builder.Services.AddHealthChecks().AddKafkaProducers(ObservabilityExtensions.ReadinessTag);

builder.AddSentinelObservability("audit-compliance", activitySources: [AuditTelemetry.ActivitySourceName],
    meters: [AuditMetrics.MeterName, "Microsoft.AspNetCore.Server.Kestrel"]);

builder.Services.AddControllers(options => { options.Filters.Add<ResponseWrapperFilter>(); })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    });
// .NET 9 builds the OpenAPI schemas from these options, so they mirror the controllers' enum format.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var errors = context.ModelState
            .Where(entry => entry.Value?.Errors.Count > 0)
            .ToDictionary(
                entry => entry.Key,
                entry => entry.Value!.Errors.Select(e => "The value is invalid or malformed.").Distinct().ToArray());

        return ApiProblems.Create(context.HttpContext, StatusCodes.Status400BadRequest,
            ApiProblems.DefaultCodeFor(StatusCodes.Status400BadRequest), "One or more validation errors occurred.",
            errors);
    };
});

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        var status = context.ProblemDetails.Status ?? StatusCodes.Status500InternalServerError;
        var code = ApiProblems.DefaultCodeFor(status);

        context.ProblemDetails.Extensions.TryAdd(ApiProblems.CodeExtension, code);
        context.ProblemDetails.Extensions.TryAdd(ApiProblems.TraceIdExtension, ApiProblems.TraceId(context.HttpContext));
        context.ProblemDetails.Type ??= ApiProblems.TypeFor(code);
    };
});
builder.Services.AddExceptionHandler<RequestCancelledExceptionHandler>();

builder.Services.AddOpenApi(options =>
{
    options.AddSentinelExamples("audit-compliance", ApiProblems.DefaultCodeFor);
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = "Sentinel - Audit & Compliance API";
        document.Info.Version = "v1";
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes["BearerAuth"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT"
        };
        return Task.CompletedTask;
    });

    options.AddOperationTransformer((operation, context, _) =>
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;

        if (metadata.Any(m => m is IAuthorizeData) && !metadata.Any(m => m is IAllowAnonymous))
            operation.Security =
            [
                new OpenApiSecurityRequirement
                {
                    {
                        new OpenApiSecurityScheme
                        {
                            Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "BearerAuth" }
                        },
                        Array.Empty<string>()
                    }
                }
            ];

        if (metadata.OfType<TenantContextAttribute>().LastOrDefault() is { } tenantContext)
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = TenantContextAttribute.HeaderName,
                In = ParameterLocation.Header,
                Required = true,
                Description = tenantContext.AllowPlatformRead
                    ? "Tenant da operação. Deve constar nas claims tenant_id do token, salvo para Platform.Read, que lê " +
                      "qualquer tenant."
                    : "Tenant da operação. Deve constar nas claims tenant_id do token.",
                Schema = new OpenApiSchema { Type = "string", Format = "uuid" }
            });
        }

        return Task.CompletedTask;
    });
});

builder.Services.AddSentinelAuthentication(builder.Configuration)
    .AddPolicy(AuditPolicies.Read, policy => policy
        .RequireClaim(SentinelClaims.Subject)
        .RequireRole(AuditRoles.Admin, AuditRoles.Read, SentinelPlatformRoles.Read))
    .AddPolicy(AuditPolicies.ReadStates, policy => policy
        .RequireClaim(SentinelClaims.Subject)
        .RequireRole(AuditRoles.Admin, AuditRoles.ReadSensitive))
    .AddPolicy(AuditPolicies.Export, policy => policy
        .RequireClaim(SentinelClaims.Subject)
        .RequireRole(AuditRoles.Admin, AuditRoles.Export));

var rateLimits = builder.Configuration.GetSection("RateLimiting");
var queriesPerMinute = rateLimits.GetValue("QueriesPerMinute", 120);
var exportsPerMinute = rateLimits.GetValue("ExportsPerMinute", 10);

builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy(RateLimitPolicies.Queries, context => FixedWindowPerIdentity(context, queriesPerMinute));
    options.AddPolicy(RateLimitPolicies.Exports, context => FixedWindowPerIdentity(context, exportsPerMinute));
    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString();

        var problem = ApiProblems.Create(context.HttpContext, StatusCodes.Status429TooManyRequests,
            ApiProblems.DefaultCodeFor(StatusCodes.Status429TooManyRequests), "Too many requests. Retry later.");

        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsJsonAsync(problem.Value, options: null,
            contentType: "application/problem+json", cancellationToken);
    };
});

builder.Services.AddAuditComplianceApplication();
builder.Services.AddAuditComplianceInfrastructure(builder.Configuration);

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
    app.MapScalarApiReference(options =>
    {
        options
            .WithTitle("Sentinel - Audit & Compliance API")
            .WithTheme(ScalarTheme.DeepSpace)
            .WithDefaultHttpClient(ScalarTarget.CSharp, ScalarClient.HttpClient)
            .AddPreferredSecuritySchemes("BearerAuth");
    }).AllowAnonymous();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<ApiRequestMeteringMiddleware>();
app.UseRateLimiter();

app.MapControllers();

// /metrics é destinado à coleta interna pelo Prometheus; não deve ser roteado pelo api-gateway.
app.MapSentinelOperationalEndpoints();

app.Run();

static RateLimitPartition<string> FixedWindowPerIdentity(HttpContext context, int permitsPerMinute)
{
    var partitionKey = context.User.FindFirst(SentinelClaims.Subject)?.Value ??
                       context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

    return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = permitsPerMinute,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0
    });
}

public partial class Program;
