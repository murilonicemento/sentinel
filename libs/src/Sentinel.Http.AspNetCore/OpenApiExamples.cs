using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;

namespace Sentinel.Http;

/// <summary>Supplies the hand-written example of a request body (see <see cref="OpenApiRequestExampleAttribute{TProvider}"/>).</summary>
public interface IOpenApiExampleProvider
{
    /// <summary>The example, serialized with the endpoint's JSON options.</summary>
    object GetExample();
}

/// <summary>
/// Documents the request body of an endpoint with a hand-written example instead of the one generated from the
/// schema. Use it on creation and update bodies, where realistic values help the consumer most.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public sealed class OpenApiRequestExampleAttribute<TProvider> : Attribute, IOpenApiRequestExample
    where TProvider : IOpenApiExampleProvider, new()
{
    public object GetExample() => new TProvider().GetExample();
}

/// <summary>Non-generic view of <see cref="OpenApiRequestExampleAttribute{TProvider}"/>, read from endpoint metadata.</summary>
public interface IOpenApiRequestExample
{
    object GetExample();
}

/// <summary>
/// The error code an endpoint returns for a status, when it is not the service's default for that status
/// (for example <c>TENANT_NOT_FOUND</c> for 404). Used only in the documented Problem Details example.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class OpenApiProblemCodeAttribute(int status, string code) : Attribute
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

/// <summary>
/// Adds a request and response example to every operation of the OpenAPI document (api-design.md: "Provide request
/// and response examples for every endpoint").
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A request body with <see cref="OpenApiRequestExampleAttribute{TProvider}"/> uses that example.</item>
/// <item>A Problem Details response gets the platform's error shape: <c>type</c> built like each service's
/// <c>ApiProblems.TypeFor</c>, the <c>code</c> from <see cref="OpenApiProblemCodeAttribute"/> or the service's
/// default for the status, <c>traceId</c>, and field errors for 400.</item>
/// <item>Every other body is generated from its schema: formats (uuid, date-time, date, uri, email), enums,
/// minimums and the <c>ResponseBaseDTO</c> envelope, whose <c>statusCode</c> and <c>success</c> follow the
/// documented status.</item>
/// </list>
/// </remarks>
public static class OpenApiExamples
{
    private const string ExampleTimestamp = "2026-01-15T12:00:00Z";
    private const string ExampleTraceId = "0af7651916cd43dd8448eb211c80319c";
    private const string ExampleUuid = "3fa85f64-5717-4562-b3fc-2c963f66afa6";
    private const string ProblemCodesAnnotation = "x-sentinel-problem-codes";
    private const int MaxDepth = 8;

    /// <param name="options">The document's options.</param>
    /// <param name="serviceName">The service name used in Problem Details <c>type</c> (<c>urn:sentinel:{service}:error:…</c>).</param>
    /// <param name="defaultCodeFor">The service's default error code for a status (each API's <c>ApiProblems.DefaultCodeFor</c>).</param>
    public static OpenApiOptions AddSentinelExamples(this OpenApiOptions options, string serviceName,
        Func<int, string> defaultCodeFor)
    {
        options.AddOperationTransformer((operation, context, _) =>
        {
            var metadata = context.Description.ActionDescriptor.EndpointMetadata;
            ApplyRequestExample(operation, metadata, context.ApplicationServices, context.Description.ActionDescriptor);

            var codes = metadata.OfType<OpenApiProblemCodeAttribute>().ToDictionary(a => a.Status, a => a.Code);
            if (codes.Count > 0)
            {
                var codeObject = new OpenApiObject();
                foreach (var (status, code) in codes)
                    codeObject[status.ToString()] = new OpenApiString(code);
                operation.Extensions[ProblemCodesAnnotation] = codeObject;
            }
            return Task.CompletedTask;
        });

        options.AddDocumentTransformer((document, _, _) =>
        {
            var generator = new SchemaExampleGenerator(document);
            foreach (var (path, item) in document.Paths)
                foreach (var (_, operation) in item.Operations)
                    FillOperation(operation, path, generator, serviceName, defaultCodeFor);
            return Task.CompletedTask;
        });

        return options;
    }

    private static void ApplyRequestExample(OpenApiOperation operation, IList<object> metadata,
        IServiceProvider services, Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor action)
    {
        var provider = metadata.OfType<IOpenApiRequestExample>().LastOrDefault();
        if (provider is null || operation.RequestBody?.Content is not { Count: > 0 } content)
            return;

        var serializerOptions = action is ControllerActionDescriptor
            ? services.GetService<IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>()?.Value.JsonSerializerOptions
            : services.GetService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()?.Value.SerializerOptions;
        var example = provider.GetExample();
        var node = JsonSerializer.SerializeToNode(example, example.GetType(),
            serializerOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web));
        foreach (var media in content.Values)
            media.Example = ToOpenApiAny(node);
    }

    private static void FillOperation(OpenApiOperation operation, string path, SchemaExampleGenerator generator,
        string serviceName, Func<int, string> defaultCodeFor)
    {
        if (operation.RequestBody?.Content is { } requestContent)
        {
            foreach (var media in requestContent.Values.Where(m => m.Example is null && m.Examples.Count == 0))
                media.Example = generator.Generate(media.Schema, status: null);
        }

        var codes = operation.Extensions.TryGetValue(ProblemCodesAnnotation, out var extension) &&
                    extension is OpenApiObject codeObject
            ? codeObject.ToDictionary(c => c.Key, c => ((OpenApiString)c.Value).Value)
            : [];
        operation.Extensions.Remove(ProblemCodesAnnotation);

        foreach (var (statusText, response) in operation.Responses)
        {
            var status = int.TryParse(statusText, out var parsed) ? parsed : 200;
            foreach (var (type, media) in response.Content)
            {
                if (media.Example is not null || media.Examples.Count > 0)
                    continue;

                media.Example = IsProblem(type, generator.Resolve(media.Schema))
                    ? Problem(status, codes.GetValueOrDefault(statusText) ?? defaultCodeFor(status), serviceName, path)
                    : generator.Generate(media.Schema, status);
            }
        }
    }

    private static bool IsProblem(string contentType, OpenApiSchema? schema) =>
        contentType.Contains("problem", StringComparison.OrdinalIgnoreCase) ||
        (schema is not null && schema.Properties.ContainsKey("title") && schema.Properties.ContainsKey("status") &&
         schema.Properties.ContainsKey("detail"));

    private static OpenApiObject Problem(int status, string code, string serviceName, string path)
    {
        var problem = new OpenApiObject
        {
            ["type"] = new OpenApiString($"urn:sentinel:{serviceName}:error:{code.ToLowerInvariant().Replace('_', '-')}"),
            ["title"] = new OpenApiString(ReasonPhrases.GetReasonPhrase(status) is { Length: > 0 } phrase
                ? phrase
                : "An error occurred"),
            ["status"] = new OpenApiInteger(status),
            ["detail"] = new OpenApiString(status == 400 ? "One or more fields are invalid." : "Description of the error."),
            ["instance"] = new OpenApiString(path),
            ["code"] = new OpenApiString(code),
            ["traceId"] = new OpenApiString(ExampleTraceId)
        };
        if (status == 400 && code == "VALIDATION_ERROR")
            problem["errors"] = new OpenApiObject
            {
                ["field"] = new OpenApiArray { new OpenApiString("The field is required.") }
            };
        return problem;
    }

    internal static IOpenApiAny ToOpenApiAny(JsonNode? node) => node switch
    {
        null => new OpenApiNull(),
        JsonObject obj => obj.Aggregate(new OpenApiObject(), (result, pair) =>
        {
            result[pair.Key] = ToOpenApiAny(pair.Value);
            return result;
        }),
        JsonArray array => array.Aggregate(new OpenApiArray(), (result, item) =>
        {
            result.Add(ToOpenApiAny(item));
            return result;
        }),
        JsonValue value => value.GetValueKind() switch
        {
            JsonValueKind.String => new OpenApiString(value.GetValue<string>()),
            JsonValueKind.True => new OpenApiBoolean(true),
            JsonValueKind.False => new OpenApiBoolean(false),
            JsonValueKind.Number when value.TryGetValue<long>(out var integer) => new OpenApiLong(integer),
            JsonValueKind.Number => new OpenApiDouble(value.GetValue<double>()),
            _ => new OpenApiNull()
        },
        _ => new OpenApiNull()
    };

    private sealed class SchemaExampleGenerator(OpenApiDocument document)
    {
        public OpenApiSchema? Resolve(OpenApiSchema? schema)
        {
            if (schema?.Reference?.Id is { } id && document.Components?.Schemas is { } schemas &&
                schemas.TryGetValue(id, out var target))
                return target;
            return schema;
        }

        public IOpenApiAny Generate(OpenApiSchema? schema, int? status) =>
            Generate(schema, status, propertyName: null, depth: 0, visiting: []);

        private IOpenApiAny Generate(OpenApiSchema? reference, int? status, string? propertyName, int depth,
            HashSet<string> visiting)
        {
            var schema = Resolve(reference);
            if (schema is null || depth > MaxDepth)
                return new OpenApiNull();

            var id = reference?.Reference?.Id;
            if (id is not null && !visiting.Add(id))
                return new OpenApiNull();

            try
            {
                if (schema.Example is not null)
                    return schema.Example;
                if (schema.Enum.Count > 0)
                    return schema.Enum.FirstOrDefault(e => e is not OpenApiNull) ?? schema.Enum[0];

                var variant = schema.AllOf.Concat(schema.OneOf).Concat(schema.AnyOf)
                    .FirstOrDefault(s => Resolve(s)?.Type != "null");
                if (variant is not null && schema.Properties.Count == 0 && schema.Type is null)
                    return Generate(variant, status, propertyName, depth + 1, visiting);

                return schema.Type switch
                {
                    "array" => new OpenApiArray { Generate(schema.Items, null, propertyName, depth + 1, visiting) },
                    "string" => String(schema, propertyName),
                    "integer" => schema.Format == "int64"
                        ? new OpenApiLong(IntegerValue(schema))
                        : new OpenApiInteger((int)IntegerValue(schema)),
                    "number" => new OpenApiDouble(NumberValue(schema)),
                    "boolean" => new OpenApiBoolean(true),
                    _ when schema.Properties.Count > 0 => Object(schema, status, depth, visiting),
                    _ when schema.AdditionalProperties is { } values => new OpenApiObject
                    {
                        ["key"] = Generate(values, null, null, depth + 1, visiting)
                    },
                    _ => new OpenApiObject()
                };
            }
            finally
            {
                if (id is not null)
                    visiting.Remove(id);
            }
        }

        private OpenApiObject Object(OpenApiSchema schema, int? status, int depth, HashSet<string> visiting)
        {
            var isEnvelope = status is not null && schema.Properties.ContainsKey("statusCode") &&
                             schema.Properties.ContainsKey("success") && schema.Properties.ContainsKey("data");
            var result = new OpenApiObject();
            foreach (var (name, property) in schema.Properties)
            {
                result[name] = (isEnvelope, name) switch
                {
                    (true, "statusCode") => new OpenApiInteger(status!.Value),
                    (true, "success") => new OpenApiBoolean(status!.Value < 400),
                    _ => Generate(property, null, name, depth + 1, visiting)
                };
            }

            return result;
        }

        private static IOpenApiAny String(OpenApiSchema schema, string? propertyName) => schema.Format switch
        {
            "uuid" => new OpenApiString(ExampleUuid),
            "date-time" => new OpenApiString(ExampleTimestamp),
            "date" => new OpenApiString("2026-01-15"),
            "time" => new OpenApiString("12:00:00"),
            "duration" => new OpenApiString("00:05:00"),
            "uri" => new OpenApiString("https://example.com/resource"),
            "email" => new OpenApiString("user@example.com"),
            _ when schema.Pattern is not null && schema.Pattern.Contains("\\d") && !schema.Pattern.Contains("[a-z",
                StringComparison.OrdinalIgnoreCase) => new OpenApiString("1"),
            _ when propertyName is not null &&
                   propertyName.Equals("tenantId", StringComparison.OrdinalIgnoreCase) => new OpenApiString("tenant-a"),
            _ when propertyName is not null &&
                   propertyName.Contains("email", StringComparison.OrdinalIgnoreCase) => new OpenApiString("user@example.com"),
            _ => new OpenApiString("string")
        };

        private static long IntegerValue(OpenApiSchema schema) =>
            schema.Minimum is { } minimum && minimum > 1 ? (long)Math.Ceiling(minimum) : 1;

        private static double NumberValue(OpenApiSchema schema)
        {
            var value = 1.5;
            if (schema.Minimum is { } minimum && (double)minimum > value)
                value = (double)minimum;
            if (schema.Maximum is { } maximum && (double)maximum < value)
                value = (double)maximum;
            return value;
        }
    }
}
