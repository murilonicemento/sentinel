using Sentinel.OpenApi.Testing;
using Xunit;

namespace Sentinel.Http.Tests;

/// <summary>What the snapshot comparison reports as a breaking change, and what it accepts as compatible.</summary>
public sealed class OpenApiContractTests
{
    private const string Baseline = """
        {
          "openapi": "3.0.1",
          "info": { "title": "demo", "version": "v1" },
          "paths": {
            "/api/v1/demo/items": {
              "post": {
                "parameters": [ { "name": "page", "in": "query", "schema": { "type": "integer" } } ],
                "requestBody": { "content": { "application/json": { "schema": {
                  "type": "object", "required": [ "name" ],
                  "properties": {
                    "name": { "type": "string" },
                    "kind": { "type": "string", "enum": [ "a", "b" ] },
                    "note": { "type": "string" } } } } } },
                "responses": { "200": { "description": "OK", "content": { "application/json": { "schema": {
                  "type": "object",
                  "properties": { "id": { "type": "string" }, "count": { "type": "integer" } } } } } } }
              }
            }
          }
        }
        """;

    [Fact]
    public void TheSameDocument_HasNoBreakingChanges() =>
        Assert.Empty(OpenApiContract.FindBreakingChanges(Baseline, Baseline));

    [Fact]
    public void AdditiveChanges_AreCompatible()
    {
        var current = Baseline
            .Replace("\"count\": { \"type\": \"integer\" }", "\"count\": { \"type\": \"integer\" }, \"extra\": { \"type\": \"string\" }")
            .Replace("[ \"a\", \"b\" ]", "[ \"a\", \"b\", \"c\" ]");

        Assert.Empty(OpenApiContract.FindBreakingChanges(Baseline, current));
    }

    [Theory]
    [InlineData("\"post\"", "\"put\"", "operation removed")]
    [InlineData("\"required\": [ \"name\" ]", "\"required\": [ \"name\", \"note\" ]", "'note' became required")]
    [InlineData(", \"count\": { \"type\": \"integer\" }", "", "'count' removed")]
    [InlineData("\"count\": { \"type\": \"integer\" }", "\"count\": { \"type\": \"string\" }", "type changed")]
    [InlineData("[ \"a\", \"b\" ]", "[ \"a\" ]", "no longer accepted")]
    [InlineData("\"200\"", "\"201\"", "response 200 removed")]
    [InlineData("{ \"name\": \"page\", \"in\": \"query\", \"schema\": { \"type\": \"integer\" } }",
        "{ \"name\": \"page\", \"in\": \"query\", \"required\": true, \"schema\": { \"type\": \"integer\" } }, { \"name\": \"q\", \"in\": \"query\", \"required\": true, \"schema\": { \"type\": \"string\" } }",
        "new required Query parameter 'q'")]
    public void AnIncompatibleChange_IsReported(string from, string to, string expected)
    {
        var current = Baseline.Replace(from, to);
        Assert.NotEqual(Baseline, current);

        Assert.Contains(OpenApiContract.FindBreakingChanges(Baseline, current), c => c.Contains(expected));
    }

    [Fact]
    public void AV1OperationWithoutExamples_FailsValidation() =>
        Assert.Contains(OpenApiContract.Validate(Baseline), p => p.Contains("has no example"));

    [Fact]
    public void AnExampleThatDoesNotFollowItsSchema_FailsValidation()
    {
        const string document = """
            {
              "openapi": "3.0.1",
              "info": { "title": "demo", "version": "v1" },
              "paths": {
                "/api/v1/demo/items": {
                  "post": {
                    "requestBody": { "content": { "application/json": {
                      "example": { "kind": "z", "note": [ "x" ] },
                      "schema": {
                        "type": "object", "required": [ "name" ],
                        "properties": {
                          "name": { "type": "string" },
                          "kind": { "type": "string", "enum": [ "a", "b" ] },
                          "note": { "type": "string" } } } } } },
                    "responses": { "204": { "description": "No Content" } }
                  }
                }
              }
            }
            """;

        var problems = OpenApiContract.Validate(document).ToList();

        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.Contains("required property 'name' is missing"));
        Assert.Contains(problems, p => p.Contains("example.kind: \"z\" is not one of the enum values"));
        Assert.Contains(problems, p => p.Contains("example.note: expected string, found array"));
    }
}
