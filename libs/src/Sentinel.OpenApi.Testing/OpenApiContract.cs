using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Microsoft.OpenApi.Readers;

namespace Sentinel.OpenApi.Testing;

/// <summary>
/// Checks a service's OpenAPI document against the rules of <c>.claude/rules/api-design.md</c> and against the
/// version kept in <c>docs/openapi</c>, so that an incompatible contract change fails the build.
/// </summary>
public static class OpenApiContract
{
    /// <summary>Set to <c>1</c> to rewrite the snapshots instead of comparing them.</summary>
    public const string UpdateVariable = "SENTINEL_UPDATE_OPENAPI";

    /// <summary>
    /// Validates <paramref name="json"/> and compares it with <c>docs/openapi/{service}.v1.json</c>.
    /// Throws <see cref="OpenApiContractException"/> listing every problem found.
    /// </summary>
    public static void Verify(string json, string service)
    {
        var problems = Validate(json).ToList();
        var snapshotPath = SnapshotPath(service);
        var normalized = Normalize(json);

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath)!);
            File.WriteAllText(snapshotPath, normalized);
        }
        else if (!File.Exists(snapshotPath))
        {
            problems.Add($"{RepoRelative(snapshotPath)} does not exist. Run the test with {UpdateVariable}=1 to create it.");
        }
        else
        {
            var snapshot = File.ReadAllText(snapshotPath);
            if (snapshot.ReplaceLineEndings("\n") != normalized)
            {
                var breaking = FindBreakingChanges(snapshot, json).ToList();
                problems.Add(breaking.Count == 0
                    ? $"The contract changed compatibly but {RepoRelative(snapshotPath)} is outdated. Run the test " +
                      $"with {UpdateVariable}=1 and commit the file."
                    : $"Breaking changes against {RepoRelative(snapshotPath)} (api-design.md: a breaking change needs " +
                      "approval, a migration plan and a new major version). If approved, run the test with " +
                      $"{UpdateVariable}=1 and commit the file:\n  - " + string.Join("\n  - ", breaking));
            }
        }

        if (problems.Count > 0)
            throw new OpenApiContractException($"OpenAPI contract of {service}:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// The document parses as OpenAPI without errors, and every <c>/api/v1</c> operation documents a success
    /// status, and an example for each request and response body.
    /// </summary>
    public static IEnumerable<string> Validate(string json)
    {
        var document = new OpenApiStringReader().Read(json, out var diagnostic);
        foreach (var error in diagnostic.Errors)
            yield return $"invalid OpenAPI: {error.Pointer} {error.Message}";
        if (document?.Paths is null)
            yield break;

        foreach (var (path, item) in document.Paths)
        {
            foreach (var (method, operation) in item.Operations)
            {
                var name = $"{method.ToString().ToUpperInvariant()} {path}";
                if (!path.StartsWith("/api/v1/", StringComparison.Ordinal))
                {
                    if (!operation.Deprecated)
                        yield return $"{name}: a route outside /api/v1 must be deprecated (ADR-0007).";
                    continue;
                }

                if (!operation.Responses.Keys.Any(status => status.StartsWith('2')))
                    yield return $"{name}: no success status documented.";
                if (operation.RequestBody?.Content is { } requestContent)
                {
                    foreach (var (type, media) in requestContent)
                    {
                        if (!HasExample(media))
                            yield return $"{name}: request body ({type}) has no example.";
                        foreach (var mismatch in ExampleMismatches(media.Example, media.Schema, "example", 0))
                            yield return $"{name}: request body ({type}) {mismatch}";
                    }
                }

                foreach (var (status, response) in operation.Responses)
                    foreach (var (type, media) in response.Content)
                    {
                        if (!HasExample(media))
                            yield return $"{name}: response {status} ({type}) has no example.";
                        foreach (var mismatch in ExampleMismatches(media.Example, media.Schema, "example", 0))
                            yield return $"{name}: response {status} ({type}) {mismatch}";
                    }
            }
        }
    }

    /// <summary>
    /// Changes from <paramref name="baselineJson"/> to <paramref name="currentJson"/> that can break an existing
    /// consumer: a removed operation or success status, a removed response property, a request property that
    /// became required, a changed property type, a removed enum value accepted in requests.
    /// </summary>
    public static IEnumerable<string> FindBreakingChanges(string baselineJson, string currentJson)
    {
        var baseline = new OpenApiStringReader().Read(baselineJson, out _);
        var current = new OpenApiStringReader().Read(currentJson, out _);

        foreach (var (path, baselineItem) in baseline.Paths)
        {
            current.Paths.TryGetValue(path, out var currentItem);
            foreach (var (method, baselineOperation) in baselineItem.Operations)
            {
                var name = $"{method.ToString().ToUpperInvariant()} {path}";
                if (currentItem is null || !currentItem.Operations.TryGetValue(method, out var currentOperation))
                {
                    yield return $"{name}: operation removed.";
                    continue;
                }

                foreach (var parameter in currentOperation.Parameters.Where(p => p.Required))
                {
                    if (!baselineOperation.Parameters.Any(p => p.Name == parameter.Name && p.In == parameter.In))
                        yield return $"{name}: new required {parameter.In} parameter '{parameter.Name}'.";
                }

                foreach (var parameter in baselineOperation.Parameters)
                {
                    if (!currentOperation.Parameters.Any(p => p.Name == parameter.Name && p.In == parameter.In))
                        yield return $"{name}: {parameter.In} parameter '{parameter.Name}' removed.";
                }

                if (baselineOperation.RequestBody?.Content is { } baselineRequest)
                {
                    foreach (var (type, media) in baselineRequest)
                    {
                        if (currentOperation.RequestBody?.Content.TryGetValue(type, out var currentMedia) != true)
                        {
                            yield return $"{name}: request body {type} removed.";
                            continue;
                        }

                        foreach (var change in CompareSchemas(media.Schema, currentMedia!.Schema, $"{name} request",
                                     request: true, depth: 0))
                            yield return change;
                    }
                }

                foreach (var (status, baselineResponse) in baselineOperation.Responses)
                {
                    if (!currentOperation.Responses.TryGetValue(status, out var currentResponse))
                    {
                        if (status.StartsWith('2'))
                            yield return $"{name}: response {status} removed.";
                        continue;
                    }

                    foreach (var (type, media) in baselineResponse.Content)
                    {
                        if (!currentResponse.Content.TryGetValue(type, out var currentMedia))
                        {
                            yield return $"{name}: response {status} {type} removed.";
                            continue;
                        }

                        foreach (var change in CompareSchemas(media.Schema, currentMedia.Schema,
                                     $"{name} response {status}", request: false, depth: 0))
                            yield return change;
                    }
                }
            }
        }
    }

    private static IEnumerable<string> CompareSchemas(OpenApiSchema? baseline, OpenApiSchema? current, string where,
        bool request, int depth)
    {
        if (baseline is null || current is null || depth > 8)
            yield break;

        if (baseline.Type is not null && current.Type is not null && baseline.Type != current.Type)
        {
            yield return $"{where}: type changed from {baseline.Type} to {current.Type}.";
            yield break;
        }

        if (request && baseline.Enum.Count > 0 && current.Enum.Count > 0)
        {
            var currentValues = current.Enum.Select(Text).ToHashSet();
            foreach (var value in baseline.Enum.Select(Text).Where(v => !currentValues.Contains(v)))
                yield return $"{where}: enum value {value} is no longer accepted.";
        }

        foreach (var (property, baselineProperty) in baseline.Properties)
        {
            if (!current.Properties.TryGetValue(property, out var currentProperty))
            {
                if (!request)
                    yield return $"{where}: property '{property}' removed.";
                continue;
            }

            foreach (var change in CompareSchemas(baselineProperty, currentProperty, $"{where}.{property}", request,
                         depth + 1))
                yield return change;
        }

        if (request)
        {
            foreach (var property in current.Required.Where(p => !baseline.Required.Contains(p)))
                yield return $"{where}: property '{property}' became required.";
        }

        foreach (var change in CompareSchemas(baseline.Items, current.Items, $"{where}[]", request, depth + 1))
            yield return change;
    }

    private static string Text(IOpenApiAny value)
    {
        using var writer = new StringWriter();
        value.Write(new Microsoft.OpenApi.Writers.OpenApiJsonWriter(writer), Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_0);
        return writer.ToString();
    }

    /// <summary>Where an example does not follow its schema: missing required property, wrong type, unknown enum value.</summary>
    private static IEnumerable<string> ExampleMismatches(IOpenApiAny? example, OpenApiSchema? schema, string where,
        int depth)
    {
        if (example is null || schema is null || depth > 8 || example is OpenApiNull)
            yield break;

        if (schema.Enum.Count > 0 && !schema.Enum.Select(Text).Contains(Text(example)))
        {
            yield return $"{where}: {Text(example)} is not one of the enum values.";
            yield break;
        }

        var actual = example switch
        {
            OpenApiObject => "object",
            OpenApiArray => "array",
            OpenApiString => "string",
            OpenApiBoolean => "boolean",
            OpenApiInteger or OpenApiLong => "integer",
            OpenApiDouble or OpenApiFloat => "number",
            _ => null
        };
        var expected = schema.Type ?? (schema.Properties.Count > 0 ? "object" : null);
        if (expected is not null && actual is not null && expected != actual &&
            !(expected == "number" && actual == "integer"))
        {
            yield return $"{where}: expected {expected}, found {actual}.";
            yield break;
        }

        if (example is OpenApiObject obj)
        {
            foreach (var required in schema.Required.Where(r => !obj.ContainsKey(r)))
                yield return $"{where}: required property '{required}' is missing.";
            foreach (var (property, value) in obj)
            {
                var propertySchema = schema.Properties.TryGetValue(property, out var declared)
                    ? declared
                    : schema.AdditionalProperties;
                foreach (var mismatch in ExampleMismatches(value, propertySchema, $"{where}.{property}", depth + 1))
                    yield return mismatch;
            }
        }
        else if (example is OpenApiArray array)
        {
            foreach (var item in array)
                foreach (var mismatch in ExampleMismatches(item, schema.Items, $"{where}[]", depth + 1))
                    yield return mismatch;
        }
    }

    private static bool HasExample(OpenApiMediaType media) => media.Example is not null || media.Examples.Count > 0;

    private static string Normalize(string json)
    {
        var node = JsonNode.Parse(json)!;
        // The server list depends on the host the document was generated for, not on the contract.
        if (node is JsonObject root)
            root.Remove("servers");
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";
    }

    private static string SnapshotPath(string service) =>
        Path.Combine(RepositoryRoot(), "docs", "openapi", $"{service}.v1.json");

    private static string RepoRelative(string path) => Path.GetRelativePath(RepositoryRoot(), path);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Sentinel.sln")))
                return directory.FullName;
        }

        throw new InvalidOperationException("Sentinel.sln not found above " + AppContext.BaseDirectory);
    }
}

public sealed class OpenApiContractException(string message) : Exception(message);
